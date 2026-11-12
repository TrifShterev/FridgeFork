using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// User management for the SuperAdmin (a façade over ASP.NET Core Identity's <c>UserManager</c>). Implemented by
/// application-api in <c>Infrastructure/Auth</c>, registered <b>scoped</b> by <c>AddAuth()</c>. It reports
/// <b>stored</b> roles (an expired Pro is still Pro here, with its <c>ProExpiresAt</c>), unlike <c>IUserAccounts</c>,
/// which reports the effective roles that go into tokens. Authorization is the caller's job.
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
    /// password: see <see cref="CreateUserResult"/>.
    /// </summary>
    Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the account's ladder roles with <see cref="Roles.StoredRolesFor"/>(<paramref name="level"/>) and sets
    /// <c>ProExpiresAt</c> (<paramref name="proExpiresAt"/> for Pro and Premium, null otherwise), in one transaction. Returns the
    /// account after the change, or null when it does not exist.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="level">The new level.</param>
    /// <param name="proExpiresAt">The plan expiry (Pro and Premium only).</param>
    /// <param name="clearPlanRequest">Also clear a pending plan request (<c>RequestedPlan</c>, <c>PlanRequestedAt</c>): the request was granted.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel level, DateTime? proExpiresAt, bool clearPlanRequest, CancellationToken cancellationToken);
}

/// <summary>The user list query.</summary>
/// <param name="Text">Free text matched (contains, case-insensitive) against e-mail and display name, or null.</param>
/// <param name="Level">Only accounts whose <b>stored</b> level is exactly this, or null for all.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="PlanRequest">Only accounts with a pending plan request (any, or one Pro / Premium period), or null for all.</param>
public sealed record ManagedUserQuery(string? Text, RoleLevel? Level, int Page, int PageSize, PlanRequestFilter? PlanRequest = null);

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
    DateTime? PlanRequestedAt = null)
{
    /// <summary>The stored level (the highest stored role).</summary>
    public RoleLevel Level => Roles.LevelOf(StoredRoles);
}

/// <summary>A new account.</summary>
/// <param name="Email">E-mail (trimmed; also the user name).</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Level">User, Pro, Premium or Admin (the caller never passes SuperAdmin).</param>
/// <param name="Password">The first password. Never log or echo it.</param>
/// <param name="ProExpiresAt">When the plan ends (UTC) for a Pro or Premium account, else null.</param>
public sealed record NewManagedUser(string Email, string? DisplayName, RoleLevel Level, string Password, DateTime? ProExpiresAt)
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
}

/// <summary>The outcome of <see cref="IUserAdministration.CreateAsync"/>.</summary>
/// <param name="User">The new account, when created.</param>
/// <param name="Failure">Why it was not created, or null.</param>
/// <param name="ErrorCodes">Identity error codes (e.g. <c>PasswordTooShort</c>), never the password.</param>
public sealed record CreateUserResult(ManagedUser? User, CreateUserFailure? Failure, IReadOnlyList<string> ErrorCodes)
{
    public static CreateUserResult Created(ManagedUser user) => new(user, null, []);

    public static CreateUserResult Failed(CreateUserFailure failure, IReadOnlyList<string> errorCodes) => new(null, failure, errorCodes);
}
