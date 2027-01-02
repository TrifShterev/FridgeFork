using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// The Owners of an organization: accounts with the <c>CompanyAdmin</c> Identity role (outside the role ladder; people see
/// "Owner"), their company user limit, and whose users the members are. Implemented by application-api in
/// <c>Infrastructure/Auth</c> (<c>IdentityUserAdministration</c>), registered <b>scoped</b> by <c>AddAuth()</c>. Who may do
/// this (the SuperAdmin) is the caller's job.
/// <para>
/// <b>One Owner change at a time per organization.</b> Everything that gives or takes the role or the account of an Owner
/// (<see cref="ChangeOwnersAsync"/>, and create, soft-delete, restore and erase in <see cref="IUserAdministration"/>) first
/// locks the organization's row, so "is a live Owner left?" holds when two SuperAdmins act at once. Lock order, always: the
/// payment provider's customer (<c>IBillingStore.RunExclusiveAsync</c>, when the caller takes it) → the organization's row →
/// account rows by ascending id → everything else. Nobody waits for the customer lock while holding a row.
/// </para>
/// </summary>
public interface ICompanyAdminRoles
{
    /// <summary>
    /// Makes a member an Owner, takes the role away from one, or both (a replacement), in <b>one</b> transaction with every
    /// consequence:
    /// <list type="bullet">
    /// <item><b>Named</b> (<see cref="OwnerChange.NameUserId"/>, a live member): the role, Premium without expiry, no pending
    /// plan request, and <c>CreatedBy</c> = the acting SuperAdmin (an Owner is nobody's user). The user limit becomes
    /// <see cref="OwnerChange.UserLimit"/>, also for someone who is an Owner already; their plan then stays.</item>
    /// <item><b>Revoked</b> (<see cref="OwnerChange.RevokeUserId"/>, a soft-deleted one too): the role and the user limit go,
    /// the plan stays. While a live Owner remains, the accounts the former one created and the former one's own account
    /// become users of the successor: the named Owner, else the longest-serving one.</item>
    /// <item>The organization had no live Owner: members created by another member (a former Owner) become users of the named
    /// one. Members created by staff stay as they are.</item>
    /// <item>The Business subscription rows follow (<c>BusinessHolder.NextHolder</c>).</item>
    /// <item>The refresh tokens of both people are revoked, with new security stamps; the caller ends the returned sessions.</item>
    /// <item>The audit rows <see cref="OwnerChange.Audit"/> builds are written, only when something changed.</item>
    /// </list>
    /// Repeatable: what is done already is skipped. A <see cref="OwnerChange.RevokeUserId"/> who is not an Owner any more is
    /// skipped when somebody is named, else it is unknown.
    /// </summary>
    /// <param name="change">What to do.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="Persistence.EntityNotFoundException">Unknown organization, or an account that is not its member.</exception>
    /// <exception cref="Persistence.StateConflictException">
    /// <c>user-deleted</c>: the named account is soft-deleted. <c>last-owner-with-subscription</c>: nobody would be left while a
    /// Business subscription runs.
    /// </exception>
    Task<OwnerChangeResult> ChangeOwnersAsync(OwnerChange change, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>
    /// The live Owners of the organization (not soft-deleted), the longest-serving first: by when they became an Owner (the
    /// newest audit row that made them one), else by when the account was created. <b>Default: nobody</b>.
    /// </summary>
    /// <param name="organizationId">The organization.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<Guid>> ListLiveOwnersAsync(Guid organizationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    /// <summary>
    /// Stores how many live accounts the Owner <paramref name="userId"/> may create
    /// (<c>ApplicationUser.CompanyUserLimit</c>). Serialized with <see cref="IUserAdministration.CreateAsync"/>'s seat check
    /// (it locks the same row). Renews the concurrency stamp, so a save that read the account earlier cannot put the old
    /// limit back. No security stamp change: sessions stay. Returns the limit before the change (a stored null counts as 0),
    /// or null when the account does not exist or is not an Owner.
    /// </summary>
    /// <param name="userId">The Owner.</param>
    /// <param name="limit">0..<see cref="CompanyUserLimits.Max"/> (the caller validates it).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int?> SetCompanyUserLimitAsync(Guid userId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The seat quota of each account among <paramref name="companyAdminIds"/>, in <b>one</b> query: its stored limit (null
    /// counts as 0) and how many live accounts (<c>DeletedAt</c> null) count as its users (<c>CreatedBy</c>). Unknown ids are
    /// missing from the result.
    /// </summary>
    /// <param name="companyAdminIds">The accounts (duplicates ignored).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyDictionary<Guid, CompanyUserQuota>> GetCompanyUserQuotasAsync(IEnumerable<Guid> companyAdminIds, CancellationToken cancellationToken);
}

/// <summary>A change of an organization's Owners (<see cref="ICompanyAdminRoles.ChangeOwnersAsync"/>).</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="ActorId">The acting SuperAdmin.</param>
/// <param name="Audit">The audit rows of the change, built inside the transaction and only when something changed.</param>
/// <param name="NameUserId">The live member who becomes an Owner, or null.</param>
/// <param name="UserLimit">The named Owner's user limit (0..<see cref="CompanyUserLimits.Max"/>).</param>
/// <param name="RevokeUserId">The Owner who loses the role, or null.</param>
public sealed record OwnerChange(
    Guid OrganizationId,
    Guid ActorId,
    Func<OwnerChangeFacts, IReadOnlyList<AuditEntry>> Audit,
    Guid? NameUserId = null,
    int UserLimit = 0,
    Guid? RevokeUserId = null);

/// <summary>What an Owner change did, for its audit rows (ids and counts, never an e-mail address).</summary>
/// <param name="Named">The named account became an Owner now (false when it was one already).</param>
/// <param name="LevelBefore">The named account's plan before, or null when nobody was named.</param>
/// <param name="UserLimitBefore">The named account's stored user limit before, or null.</param>
/// <param name="Revoked">The role was taken away from <see cref="OwnerChange.RevokeUserId"/> now.</param>
/// <param name="SuccessorId">The live Owner who takes over from the revoked one, or null when nobody is left.</param>
/// <param name="AccountsMoved">Accounts that count as the successor's (or the named Owner's) users now and did not before.</param>
/// <param name="SubscriptionsMoved">Business subscription rows that got another holder.</param>
/// <param name="NamedSessionsEnded">Sessions of the named account that ended.</param>
/// <param name="RevokedSessionsEnded">Sessions of the revoked account that ended.</param>
public sealed record OwnerChangeFacts(
    bool Named,
    RoleLevel? LevelBefore,
    int? UserLimitBefore,
    bool Revoked,
    Guid? SuccessorId,
    int AccountsMoved,
    int SubscriptionsMoved,
    int NamedSessionsEnded,
    int RevokedSessionsEnded);

/// <summary>A finished Owner change.</summary>
/// <param name="SubscriptionsMoved">Business subscription rows that got another holder.</param>
/// <param name="EndedSessions">The sessions (token families) whose refresh tokens were revoked.</param>
public sealed record OwnerChangeResult(int SubscriptionsMoved, IReadOnlyList<Guid> EndedSessions);

/// <summary>An Owner's seats.</summary>
/// <param name="Limit">How many live accounts it may create (a stored null counts as 0).</param>
/// <param name="Used">
/// Live accounts (not soft-deleted) that count as its users. May exceed <paramref name="Limit"/> after a restore, a lowered
/// limit or an Owner change.
/// </param>
public sealed record CompanyUserQuota(int Limit, int Used)
{
    /// <summary>No quota at all (an unknown account): fail closed.</summary>
    public static CompanyUserQuota None { get; } = new(0, 0);

    /// <summary>True while another account may be created (<see cref="Used"/> &lt; <see cref="Limit"/>).</summary>
    public bool CanCreate => Used < Limit;
}

/// <summary>The bounds of an Owner's user limit (also the database check constraint).</summary>
public static class CompanyUserLimits
{
    /// <summary>The smallest limit (no member may be created).</summary>
    public const int Min = 0;

    /// <summary>The largest limit.</summary>
    public const int Max = 10_000;
}
