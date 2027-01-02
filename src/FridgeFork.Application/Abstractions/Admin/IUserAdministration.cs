using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// User management for Admins and the SuperAdmin (a façade over ASP.NET Core Identity's <c>UserManager</c>). Implemented
/// by application-api in <c>Infrastructure/Auth</c>, registered <b>scoped</b> by <c>AddAuth()</c>. It reports
/// <b>stored</b> roles (an expired Pro is still Pro here, with its <c>ProExpiresAt</c>), unlike <c>IUserAccounts</c>,
/// which reports the effective roles that go into tokens. Authorization (who may act on whom) is the caller's job.
/// <para>
/// <b>Deleted accounts.</b> A soft-deleted account has <c>DeletedAt</c> / <c>DeletedBy</c> set and
/// <c>LockoutEnd</c> = <see cref="DateTimeOffset.MaxValue"/>, which reuses the "disabled account" rule: sign-in, refresh,
/// password reset, SMS and external sign-in all refuse it. It stays in the database until a SuperAdmin restores or erases it.
/// </para>
/// </summary>
public interface IUserAdministration
{
    /// <summary>A page of accounts, ordered by e-mail.</summary>
    Task<ManagedUserPage> ListAsync(ManagedUserQuery query, CancellationToken cancellationToken);

    /// <summary>One account, or null.</summary>
    Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Creates an account with a confirmed e-mail (also the user name), the password (checked by Identity's password
    /// validators; never stored in clear, never logged) and the stored roles of <see cref="NewManagedUser.Level"/>
    /// (<see cref="Roles.StoredRolesFor"/>), all in one transaction. Never throws for a taken e-mail or a rejected
    /// password: see <see cref="CreateUserResult"/>. The first live Owner of an organization
    /// (<see cref="NewManagedUser.CompanyAdmin"/>) takes over the users of its former Owners.
    /// </summary>
    Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the account's ladder roles with <see cref="Roles.StoredRolesFor"/>(<paramref name="level"/>) and sets
    /// <c>ProExpiresAt</c> (<paramref name="proExpiresAt"/> for Pro and Premium, null otherwise), in one transaction that first
    /// locks the account's row, so parallel changes of one account run one after another. Returns the account after the change,
    /// or null when it does not exist.
    /// <para>
    /// The security stamp changes only when the old or the new level is Admin or above. A plan change keeps it, so links sent
    /// by e-mail before (password reset) survive a payment that arrives meanwhile. Sessions do not depend on the stamp: the
    /// caller ends them by revoking the refresh tokens.
    /// </para>
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="level">The new level.</param>
    /// <param name="proExpiresAt">The plan expiry (Pro and Premium only).</param>
    /// <param name="clearPlanRequest">Also clear a pending plan request (<c>RequestedPlan</c>, <c>PlanRequestedAt</c>): the request was granted.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel level, DateTime? proExpiresAt, bool clearPlanRequest, CancellationToken cancellationToken);

    /// <summary>
    /// The same change, decided from the account's current state <b>under the row lock</b> and written together with its audit
    /// row in one transaction: the role and the audit row are both there or both missing, and a repeated call that finds the
    /// wanted state decides "nothing" and writes nothing. Used by billing, where the same event may arrive twice or in parallel.
    /// Returns the account after the change (or unchanged), or null when it does not exist.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="decide">
    /// The wanted change for the locked account (stored roles, expiry, deletion and membership are current; no organization
    /// name, no <see cref="ManagedUser.StartedPrepaidPlan"/>), or null for no change. It may run more than once (a retried
    /// transaction), so it must have no side effects.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>The default body (for test doubles written before this member) refuses; the Identity store implements it.</remarks>
    Task<ManagedUser?> SetRoleAsync(Guid userId, Func<ManagedUser, RoleChange?> decide, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This user store cannot decide a role change under a lock.");

    /// <summary>
    /// Sets the account's price region (<c>ApplicationUser.PriceRegion</c>) and nothing else (no security stamp change: the
    /// region is not in the token). Returns the account after the change, or null when it does not exist. A running
    /// subscription keeps the price it was bought at; the new region applies to the next checkout.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="region">The new region.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>The default body (for test doubles written before this member) refuses; the Identity store implements it.</remarks>
    Task<ManagedUser?> SetPriceRegionAsync(Guid userId, Domain.Billing.PriceRegion region, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This user store cannot change price regions.");

    /// <summary>
    /// Records that the account started its one free trial (<c>ApplicationUser.TrialUsedAt</c> = <paramref name="atUtc"/>)
    /// when it is still null; nothing else changes (no security stamp change). Locks the account's row first, so of several
    /// parallel calls exactly one gets true; false when it was set before or the account does not exist.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="atUtc">When the trial started.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>The default body (for test doubles written before this member) records nothing; the Identity store implements it.</remarks>
    Task<bool> MarkTrialUsedAsync(Guid userId, DateTime atUtc, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    /// <summary>
    /// Soft-deletes an account, in one transaction: <c>DeletedAt</c> = <paramref name="nowUtc"/>, <c>DeletedBy</c> =
    /// <paramref name="deletedBy"/>, lockout enabled with <c>LockoutEnd</c> = <see cref="DateTimeOffset.MaxValue"/>, and a
    /// new security stamp. Idempotent: an account that is already deleted keeps its first <c>DeletedAt</c> /
    /// <c>DeletedBy</c>. Refresh tokens are not touched here (the caller revokes the sessions). Returns the account after
    /// the change, or null when it does not exist. Throws <see cref="Persistence.StateConflictException"/>
    /// (<c>last-owner-with-subscription</c>) for the last live Owner of an organization whose Business subscription runs.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="deletedBy">
    /// The acting admin, or the user themselves (<paramref name="deletedBy"/> = <paramref name="userId"/>) for a self-service
    /// deletion (<c>DELETE /me</c>); always from the access token. The store treats both the same.
    /// </param>
    /// <param name="nowUtc">The request's "now".</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ManagedUser?> SoftDeleteAsync(Guid userId, Guid deletedBy, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes a soft delete, in one transaction: <c>DeletedAt</c> and <c>DeletedBy</c> cleared, <c>LockoutEnd</c> = null,
    /// the failed-sign-in counter and window reset, and a new security stamp. Idempotent: an account that is not deleted
    /// is returned unchanged. Returns the account after the change, or null when it does not exist.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ManagedUser?> RestoreAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Permanently erases a soft-deleted account, in <b>one transaction</b> (inside the context's execution strategy):
    /// <list type="number">
    /// <item>No such account → <see cref="EraseUserOutcome.NotFound"/>; not soft-deleted →
    /// <see cref="EraseUserOutcome.NotDeleted"/>. Nothing is written.</item>
    /// <item><c>IUserContentEraser.EraseUserContentAsync</c> on the same context and transaction. Admin history →
    /// roll back, <see cref="EraseUserOutcome.HasAdminHistory"/>.</item>
    /// <item>Delete the Identity user (the foreign keys cascade or set null), commit →
    /// <see cref="EraseUserOutcome.Erased"/>.</item>
    /// </list>
    /// An Owner's users become the longest-serving live Owner's. Throws <see cref="Persistence.StateConflictException"/>
    /// (<c>last-owner-with-subscription</c>) for an Owner, or a former one who still holds the Business subscription, while it
    /// runs and the organization has no live Owner.
    /// Files are never deleted here: <see cref="EraseUserResult.StorageKeys"/> lists the avatar and the deleted recipes'
    /// photos, which the caller removes through the storage port after the commit.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<EraseUserResult> EraseAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>A role change decided under the account's row lock.</summary>
/// <param name="Level">The new level (its stored roles replace the account's ladder roles).</param>
/// <param name="ProExpiresAt">The plan expiry (Pro and Premium only).</param>
/// <param name="ClearPlanRequest">Also clear a pending plan request.</param>
/// <param name="Audit">The audit row, written in the same transaction.</param>
public sealed record RoleChange(RoleLevel Level, DateTime? ProExpiresAt, bool ClearPlanRequest, AuditEntry Audit);

/// <summary>The user list query.</summary>
/// <param name="Text">Free text matched (contains, case-insensitive) against e-mail and display name, or null.</param>
/// <param name="Level">Only accounts whose <b>stored</b> level is exactly this, or null for all.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="PlanRequest">Only accounts with a pending plan request (any, or one Pro / Premium period), or null for all.</param>
/// <param name="Status">Active accounts (the default), soft-deleted ones, or all.</param>
/// <param name="OrganizationId">Only members of this organization (<c>ApplicationUser.OrganizationId</c>), or null for all.</param>
public sealed record ManagedUserQuery(
    string? Text,
    RoleLevel? Level,
    int Page,
    int PageSize,
    PlanRequestFilter? PlanRequest = null,
    UserStatusFilter Status = UserStatusFilter.Active,
    Guid? OrganizationId = null);

/// <summary>The deleted-state filter of the user list. On the wire: <c>active</c>, <c>deleted</c>, <c>all</c>.</summary>
public enum UserStatusFilter
{
    /// <summary>Accounts that are not soft-deleted (<c>DeletedAt</c> null).</summary>
    Active = 0,

    /// <summary>Soft-deleted accounts only.</summary>
    Deleted = 1,

    /// <summary>Every account.</summary>
    All = 2,
}

/// <summary>How <see cref="IUserAdministration.EraseAsync"/> ended.</summary>
public enum EraseUserOutcome
{
    /// <summary>The account and its content are gone.</summary>
    Erased = 0,

    /// <summary>No such account.</summary>
    NotFound = 1,

    /// <summary>The account is not soft-deleted; nothing was written (409 <c>user-not-deleted</c>).</summary>
    NotDeleted = 2,

    /// <summary>The account has review history (<c>ApprovalBatches</c>); nothing was written (409 <c>user-has-admin-history</c>).</summary>
    HasAdminHistory = 3,
}

/// <summary>The outcome of <see cref="IUserAdministration.EraseAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="StorageKeys">When <see cref="EraseUserOutcome.Erased"/>: the storage keys to delete after the commit (uploaded avatar, deleted recipes' photos); empty otherwise.</param>
/// <param name="RecipesAnonymised">Public recipes kept without an author (Erased only).</param>
/// <param name="RecipesDeleted">Other recipes of the account deleted (Erased only).</param>
public sealed record EraseUserResult(EraseUserOutcome Outcome, IReadOnlyList<string> StorageKeys, int RecipesAnonymised = 0, int RecipesDeleted = 0)
{
    /// <summary>A refusal or a miss: nothing was written.</summary>
    public static EraseUserResult Of(EraseUserOutcome outcome) => new(outcome, []);
}

/// <summary>
/// The pending-plan-request filter of the user list. On the wire: <c>any</c>, <c>proMonthly</c>, <c>proYearly</c>,
/// <c>premiumMonthly</c>, <c>premiumYearly</c>. Every value except <see cref="Any"/> has the name of the
/// <see cref="Domain.Users.RequestedPlan"/> it selects.
/// </summary>
public enum PlanRequestFilter
{
    /// <summary>Any pending plan request.</summary>
    Any = 1,
    ProMonthly = 2,
    ProYearly = 3,
    PremiumMonthly = 4,
    PremiumYearly = 5,
}

/// <summary>A page of accounts.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Accounts matching the query.</param>
public sealed record ManagedUserPage(IReadOnlyList<ManagedUser> Items, int TotalCount);

/// <summary>An account as user management sees it. Never carries the password hash or authenticator key.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="StoredRoles">Stored Identity role names.</param>
/// <param name="ProExpiresAt">When the paid plan (Pro or Premium) ends (UTC), or null.</param>
/// <param name="TwoFactorEnabled">2FA is on.</param>
/// <param name="CreatedAt">Created (UTC).</param>
/// <param name="LockoutEnd">When the current lockout ends, or null.</param>
/// <param name="RequestedPlan">A pending plan request, or None.</param>
/// <param name="PlanRequestedAt">When it was requested (UTC), or null.</param>
/// <param name="DeletedAt">When the account was soft-deleted (UTC), or null when it is active.</param>
/// <param name="OrganizationId">The organization (company) the account belongs to, or null.</param>
/// <param name="OrganizationName">That organization's name, or null.</param>
/// <param name="PriceRegion">The account's price list (set at creation from the registration country; changed only by an Admin).</param>
public sealed record ManagedUser(
    Guid Id,
    string Email,
    string? DisplayName,
    IReadOnlyList<string> StoredRoles,
    DateTime? ProExpiresAt,
    bool TwoFactorEnabled,
    DateTime CreatedAt,
    DateTimeOffset? LockoutEnd,
    Domain.Users.RequestedPlan RequestedPlan = Domain.Users.RequestedPlan.None,
    DateTime? PlanRequestedAt = null,
    DateTime? DeletedAt = null,
    Guid? OrganizationId = null,
    string? OrganizationName = null,
    Domain.Billing.PriceRegion PriceRegion = Domain.Billing.PriceRegion.Europe)
{
    /// <summary>True when the account holds the <c>CompanyAdmin</c> role (outside the ladder: <see cref="Level"/> ignores it).</summary>
    public bool IsCompanyAdmin => Roles.IsCompanyAdmin(StoredRoles);

    /// <summary>True when the account belongs to an organization.</summary>
    public bool IsOrganizationMember => OrganizationId is not null;

    /// <summary>The stored level (the highest stored role).</summary>
    public RoleLevel Level => Roles.LevelOf(StoredRoles);

    /// <summary>
    /// The plan of a paid prepaid year that has started by the clock but is not in the stored roles yet (the billing job
    /// writes it down), or null. For display only: the rules of user management use the stored <see cref="Level"/>.
    /// </summary>
    public Application.Billing.PrepaidPlan? StartedPrepaidPlan { get; init; }

    /// <summary>True when the account is soft-deleted.</summary>
    public bool IsDeleted => DeletedAt is not null;
}

/// <summary>A new account.</summary>
/// <param name="Email">E-mail (trimmed; also the user name).</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Level">User, Pro, Premium or Admin (the caller never passes SuperAdmin).</param>
/// <param name="Password">The first password. Never log or echo it.</param>
/// <param name="ProExpiresAt">When the plan ends (UTC) for a Pro or Premium account, else null.</param>
/// <param name="OrganizationId">The organization the account belongs to from the start (company accounts), or null.</param>
/// <param name="CompanyAdmin">Also give the <c>CompanyAdmin</c> role (needs <paramref name="OrganizationId"/>).</param>
/// <param name="CreatedBy">
/// The account that creates this one (the acting Admin, SuperAdmin or company admin, from the access token); stored as
/// <c>ApplicationUser.CreatedBy</c>. Null only for accounts no one creates on someone's behalf.
/// </param>
/// <param name="CompanyUserLimit">
/// For a company admin (<paramref name="CompanyAdmin"/> true) only: how many live accounts it may create
/// (0..<see cref="Companies.CompanyUserLimits.Max"/>). Ignored for any other account.
/// </param>
/// <param name="EnforceCreatorLimit">
/// Enforce the seat limit of <paramref name="CreatedBy"/> atomically with the insert: inside the transaction the creator's
/// row is locked, its stored <c>CompanyUserLimit</c> is read (null counts as 0) and its live created accounts are
/// counted; when the count is at or above the limit nothing is written and the result is
/// <see cref="CreateUserFailure.CompanyUserLimitReached"/> with <see cref="CreateUserResult.Quota"/>. Needs
/// <paramref name="CreatedBy"/>.
/// </param>
/// <param name="CountryCode">The country entered for the account (ISO 3166-1 alpha-2, upper case; stored as its profile country), or null.</param>
/// <param name="PriceRegion">The account's price region, derived by the caller from <paramref name="CountryCode"/> (else Europe).</param>
public sealed record NewManagedUser(
    string Email,
    string? DisplayName,
    RoleLevel Level,
    string Password,
    DateTime? ProExpiresAt,
    Guid? OrganizationId = null,
    bool CompanyAdmin = false,
    Guid? CreatedBy = null,
    int? CompanyUserLimit = null,
    bool EnforceCreatorLimit = false,
    string? CountryCode = null,
    Domain.Billing.PriceRegion PriceRegion = Domain.Billing.PriceRegion.Europe)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"NewManagedUser {{ Email = {Email}, Level = {Level} }}";
}

/// <summary>Why creating an account failed.</summary>
public enum CreateUserFailure
{
    /// <summary>The e-mail (or user name) is already used.</summary>
    EmailTaken = 0,

    /// <summary>Identity's password validators rejected the password (<see cref="CreateUserResult.ErrorCodes"/>).</summary>
    InvalidPassword = 1,

    /// <summary>Identity rejected the e-mail or user name format.</summary>
    InvalidEmail = 2,

    /// <summary>
    /// The creator (<see cref="NewManagedUser.CreatedBy"/>) already has as many live accounts as its company user limit
    /// allows (<see cref="NewManagedUser.EnforceCreatorLimit"/>); nothing was written (<see cref="CreateUserResult.Quota"/>).
    /// </summary>
    CompanyUserLimitReached = 3,
}

/// <summary>The outcome of <see cref="IUserAdministration.CreateAsync"/>.</summary>
/// <param name="User">The new account, when created.</param>
/// <param name="Failure">Why it was not created, or null.</param>
/// <param name="ErrorCodes">Identity error codes (e.g. <c>PasswordTooShort</c>), never the password.</param>
/// <param name="Quota">The creator's seat quota when <see cref="CreateUserFailure.CompanyUserLimitReached"/>, else null.</param>
public sealed record CreateUserResult(
    ManagedUser? User,
    CreateUserFailure? Failure,
    IReadOnlyList<string> ErrorCodes,
    Companies.CompanyUserQuota? Quota = null)
{
    public static CreateUserResult Created(ManagedUser user) => new(user, null, []);

    public static CreateUserResult Failed(CreateUserFailure failure, IReadOnlyList<string> errorCodes) => new(null, failure, errorCodes);

    /// <summary>The creator's seat limit is reached; nothing was written.</summary>
    public static CreateUserResult LimitReached(Companies.CompanyUserQuota quota) =>
        new(null, CreateUserFailure.CompanyUserLimitReached, [], quota);
}
