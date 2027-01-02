using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Companies;

/// <summary>Problem codes of the company tools (<c>/api/v1/company</c>) and the organization screens.</summary>
public static class CompanyProblemCodes
{
    /// <summary>The caller's organization is deactivated: the company tools are closed (403).</summary>
    public const string CompanyInactive = "company-inactive";

    /// <summary>An Owner decides only on recipes that become <b>private</b>; public requests stay with the Admins (403).</summary>
    public const string PublicApprovalForbidden = "company-public-approval-forbidden";

    /// <summary>Another organization already has this registry id (after normalization; 409).</summary>
    public const string RegistryIdTaken = "registry-id-taken";

    /// <summary>The organization still has members, soft-deleted ones included (409).</summary>
    public const string OrganizationNotEmpty = "organization-not-empty";

    /// <summary>
    /// The Owner already has as many live accounts as its user limit allows (409, extensions <c>limit</c> and
    /// <c>used</c>).
    /// </summary>
    public const string CompanyUserLimitReached = "company-user-limit-reached";

    /// <summary>
    /// The organization would have no live Owner left while its Business subscription runs (409): make another user the Owner
    /// first, or end the subscription.
    /// </summary>
    public const string LastOwnerWithSubscription = "last-owner-with-subscription";
}

/// <summary>
/// The Owner's seats are all taken: it already has <see cref="Used"/> live accounts it created and its limit is
/// <see cref="Limit"/>. Maps to <b>409</b> <c>company-user-limit-reached</c> with the extensions <c>code</c>,
/// <c>limit</c> and <c>used</c>. Nothing was written.
/// </summary>
public sealed class CompanyUserLimitReachedException : Exception
{
    public CompanyUserLimitReachedException(int limit, int used)
        : base($"The company user limit ({limit}) is reached ({used} used).")
    {
        Limit = limit;
        Used = used;
    }

    public CompanyUserLimitReachedException()
        : base("The company user limit is reached.")
    {
    }

    public CompanyUserLimitReachedException(string message)
        : base(message)
    {
    }

    public CompanyUserLimitReachedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The Owner's limit.</summary>
    public int Limit { get; }

    /// <summary>Live accounts it created.</summary>
    public int Used { get; }
}

/// <summary>
/// The acting Owner, re-read from the database on every request (never from a token claim alone).
/// </summary>
/// <param name="ActorId">The Owner (from the access token).</param>
/// <param name="Ip">The caller's IP address, or null.</param>
/// <param name="OrganizationId">Their organization (from the database, never from the client).</param>
/// <param name="OrganizationName">Its name.</param>
/// <param name="Plan">The organization's paid plan (from the database).</param>
/// <param name="BusinessExpiresAt">When its Business plan ends (UTC), or null.</param>
public sealed record CompanyActor(
    Guid ActorId,
    string? Ip,
    Guid OrganizationId,
    string OrganizationName,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    DateTimeOffset? BusinessExpiresAt = null)
{
    /// <summary>
    /// True when the organization's Business plan gives access at <paramref name="now"/> (the actor exists only for an active
    /// organization): every member account then has the Business tier.
    /// </summary>
    public bool BusinessActiveAt(DateTimeOffset now) => Users.BusinessAccess.IsActive(Plan, organizationActive: true, BusinessExpiresAt, now);

    /// <summary>The actor for auditing and moderation writes.</summary>
    public ActorContext Actor => new(ActorId, Ip);
}

/// <summary>
/// The checks every company handler runs itself, behind the endpoint's <c>companyadmin</c> policy (defence in depth):
/// <list type="number">
/// <item><see cref="RequireCompanyAdminAsync"/>: the caller is signed in (401) and, in the database <b>now</b>, holds the
/// <c>CompanyAdmin</c> role in an organization (403 otherwise, also when the role was revoked after the token was issued);
/// the organization is active (403 <c>company-inactive</c>).</item>
/// <item><see cref="RequireMemberAsync"/>: the target account (an id from the URL, never trusted) belongs to the
/// caller's organization; otherwise 404, so another company's user and an unknown id look the same.</item>
/// <item><see cref="EnsureCanWrite"/> before a user or fridge write: never the caller themself (403
/// <c>cannot-manage-self</c>), never another Owner or an Admin (403 <c>user-not-manageable</c>), never a
/// soft-deleted account (409 <c>user-deleted</c>).</item>
/// </list>
/// </summary>
public static class CompanyAccess
{
    /// <summary>The acting Owner, or 401 (guest) / 403 (not an Owner now; deactivated organization).</summary>
    public static async Task<CompanyActor> RequireCompanyAdminAsync(
        this ICurrentUser caller,
        ICompanyDirectory directory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(directory);
        var userId = caller.RequireSignedIn();
        var context = await directory.GetCompanyAdminContextAsync(userId, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: true);
        if (!context.OrganizationActive)
        {
            throw new ActionForbiddenException(CompanyProblemCodes.CompanyInactive, "The organization is deactivated.");
        }

        return new CompanyActor(
            userId, caller.IpAddress, context.OrganizationId, context.OrganizationName, context.Plan, context.BusinessExpiresAt);
    }

    /// <summary>404 unless <paramref name="userId"/> is a member (soft-deleted ones included) of the actor's organization.</summary>
    public static async Task RequireMemberAsync(
        this CompanyActor actor,
        ICompanyDirectory directory,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(directory);
        if (userId == Guid.Empty || !await directory.IsMemberAsync(actor.OrganizationId, userId, cancellationToken))
        {
            throw new EntityNotFoundException("User", userId.ToString());
        }
    }

    /// <summary>
    /// The member account (<see cref="RequireMemberAsync"/>, then read through user management), or 404. The organization
    /// is checked again on the account read, so a member moved meanwhile is never acted on.
    /// </summary>
    public static async Task<ManagedUser> RequireMemberAccountAsync(
        this CompanyActor actor,
        ICompanyDirectory directory,
        IUserAdministration users,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        await actor.RequireMemberAsync(directory, userId, cancellationToken);
        var account = await users.FindAsync(userId, cancellationToken);
        if (account is null || account.OrganizationId != actor.OrganizationId)
        {
            throw new EntityNotFoundException("User", userId.ToString());
        }

        return account;
    }

    /// <summary>
    /// The write guards on a member: 403 <c>cannot-manage-self</c> for the caller's own account, 403
    /// <c>user-not-manageable</c> for another Owner (or an account at Admin level), 409 <c>user-deleted</c> for a
    /// soft-deleted account.
    /// </summary>
    public static void EnsureCanWrite(CompanyActor actor, ManagedUser target)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(target);
        if (target.Id == actor.ActorId)
        {
            throw new ActionForbiddenException(UserProblemCodes.CannotManageSelf, "An Owner does not manage their own account here.");
        }

        if (target.IsCompanyAdmin || target.Level >= RoleLevel.Admin)
        {
            throw new ActionForbiddenException(UserProblemCodes.UserNotManageable, "Only the SuperAdmin manages Owners.");
        }

        if (target.IsDeleted)
        {
            throw new StateConflictException(UserProblemCodes.UserDeleted, "The account is soft-deleted.");
        }
    }

    /// <summary>
    /// The member's <b>effective</b> level: its stored ladder level, falling back to User once a Pro or Premium plan has
    /// expired (company plans have no expiry, but an account may carry one from before). The company tools read and
    /// sync the member's plan with it ("the target's tier").
    /// </summary>
    public static RoleLevel EffectiveLevel(ManagedUser user, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(user);
        var expired = user.ProExpiresAt is { } expires && DateTime.SpecifyKind(expires, DateTimeKind.Utc) <= nowUtc;
        if (!expired)
        {
            return user.Level;
        }

        return Roles.LevelOf(user.StoredRoles.Where(role =>
            !string.Equals(role, Roles.Pro, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(role, Roles.Premium, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Audit details of a company action: always <c>scope</c> = <c>company</c> and the organization id.</summary>
    internal static string Details(this CompanyActor actor, Dictionary<string, object?> details)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(details);
        details["scope"] = "company";
        details["organizationId"] = actor.OrganizationId;
        return System.Text.Json.JsonSerializer.Serialize(details);
    }
}
