using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Users;

/// <summary>
/// A role user management can give through the API. Admins give <c>user</c>, <c>pro</c> and <c>premium</c>; only the
/// SuperAdmin also gives <c>admin</c>. SuperAdmin is not one of them: it is created only with the importer
/// (<c>create-admin --role SuperAdmin</c>).
/// </summary>
public enum ManagedRole
{
    User = 1,
    Pro = 2,
    Premium = 3,
    Admin = 4,
}

/// <summary>Problem codes of user management.</summary>
public static class UserProblemCodes
{
    /// <summary>The e-mail is already used by another account (409).</summary>
    public const string EmailTaken = "email-taken";

    /// <summary>Nobody manages their own account here (403).</summary>
    public const string CannotManageSelf = "cannot-manage-self";

    /// <summary>The target account is at or above what the caller may manage: Admin accounts for an Admin, SuperAdmin accounts for anyone (403).</summary>
    public const string UserNotManageable = "user-not-manageable";

    /// <summary>The caller may not give this role (an Admin giving <c>admin</c>; 403).</summary>
    public const string RoleNotAssignable = "role-not-assignable";

    /// <summary>The account is soft-deleted: restore it first (409).</summary>
    public const string UserDeleted = "user-deleted";

    /// <summary>A permanent erase needs a soft-deleted account (409).</summary>
    public const string UserNotDeleted = "user-not-deleted";

    /// <summary>The account has review history (approval batches) and cannot be erased (409).</summary>
    public const string UserHasAdminHistory = "user-has-admin-history";

    /// <summary>A company member cannot be given an Admin role (409): company accounts stay at User, Pro or Premium.</summary>
    public const string CompanyMemberNotPromotable = "company-member-not-promotable";
}

/// <summary>User list input (<c>GET /api/v1/admin/users</c>).</summary>
/// <param name="Q">Free text (max 100 chars), matched against e-mail and display name (contains, case-insensitive).</param>
/// <param name="Role">Only accounts at exactly this level (user, pro, premium, admin, superAdmin), or null.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
/// <param name="RequestedPlan">
/// Only accounts with a pending plan request: <c>any</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or
/// <c>premiumYearly</c>; null for all.
/// </param>
/// <param name="Status"><c>active</c> (default: not soft-deleted), <c>deleted</c> or <c>all</c>.</param>
/// <param name="OrganizationId">Only members of this organization (company), or null for all.</param>
public sealed record AdminUserListRequest(
    string? Q,
    RoleLevel? Role,
    int? Page,
    int? PageSize,
    PlanRequestFilter? RequestedPlan = null,
    UserStatusFilter? Status = null,
    Guid? OrganizationId = null)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxTextLength = 100;
}

/// <summary>Rules for <see cref="AdminUserListRequest"/>.</summary>
public sealed class AdminUserListRequestValidator : AbstractValidator<AdminUserListRequest>
{
    public AdminUserListRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(AdminUserListRequest.MaxTextLength).PlainTextLine();
        RuleFor(r => r.Role).IsInEnum().NotEqual(RoleLevel.None).When(r => r.Role is not null);
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, AdminUserListRequest.MaxPageSize).When(r => r.PageSize is not null);
        RuleFor(r => r.RequestedPlan).IsInEnum().When(r => r.RequestedPlan is not null);
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.OrganizationId).NotEqual(Guid.Empty).When(r => r.OrganizationId is not null);
    }
}

/// <summary>An account in user management.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="RoleLevel">
/// The stored level, or the level of a paid prepaid year that has started by the clock and is not recorded yet (the list's
/// level filter looks at the stored level only). A Pro or Premium account whose <c>proExpiresAt</c> has passed is still
/// <c>pro</c> / <c>premium</c> here but gets User features.
/// </param>
/// <param name="ProExpiresAt">When the paid plan (Pro or Premium) ends (UTC), or null (no expiry, or not a paid plan).</param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled (Admins enrol at their first sign-in).</param>
/// <param name="CreatedAt">Created (UTC).</param>
/// <param name="LockedOut">Locked out right now (too many failed sign-ins, or soft-deleted).</param>
/// <param name="RequestedPlan">
/// A pending plan request (<c>none</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c>, <c>premiumYearly</c>):
/// grant it with <c>PUT /admin/users/{id}/role</c> (<c>pro</c> or <c>premium</c>).
/// </param>
/// <param name="PlanRequestedAt">When the plan request was made (UTC), or null.</param>
/// <param name="DeletedAt">When the account was soft-deleted (UTC; it cannot sign in), or null for an active account.</param>
/// <param name="OrganizationId">The organization (company) the account belongs to, or null.</param>
/// <param name="OrganizationName">That organization's name (plain text), or null.</param>
/// <param name="IsCompanyAdmin">
/// True for an Owner of a company (the <c>CompanyAdmin</c> role, outside the ladder): only the SuperAdmin manages these accounts
/// (403 <c>user-not-manageable</c> for an Admin).
/// </param>
/// <param name="PriceRegion">
/// The account's price list (<c>europe</c> or <c>bulgaria</c>): set once at creation from the sign-up country, changed only
/// with <c>PUT /admin/users/{id}/price-region</c>. A running subscription keeps the price it was bought at.
/// </param>
public sealed record AdminUserDto(
    Guid Id,
    string Email,
    string? DisplayName,
    RoleLevel RoleLevel,
    DateTimeOffset? ProExpiresAt,
    bool TwoFactorEnabled,
    DateTimeOffset CreatedAt,
    bool LockedOut,
    Domain.Users.RequestedPlan RequestedPlan,
    DateTimeOffset? PlanRequestedAt,
    DateTimeOffset? DeletedAt,
    Guid? OrganizationId,
    string? OrganizationName,
    bool IsCompanyAdmin,
    Domain.Billing.PriceRegion PriceRegion)
{
    public static AdminUserDto From(ManagedUser user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new AdminUserDto(
            user.Id,
            user.Email,
            user.DisplayName,
            user.StartedPrepaidPlan?.Level ?? user.Level,
            Utc.From(user.StartedPrepaidPlan?.Until ?? user.ProExpiresAt),
            user.TwoFactorEnabled,
            Utc.From(user.CreatedAt),
            user.LockoutEnd > now,
            user.RequestedPlan,
            Utc.From(user.PlanRequestedAt),
            Utc.From(user.DeletedAt),
            user.OrganizationId,
            user.OrganizationName,
            user.IsCompanyAdmin,
            user.PriceRegion);
    }
}

/// <summary>A page of accounts.</summary>
/// <param name="Items">The page, ordered by e-mail.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Accounts matching the query.</param>
public sealed record AdminUserListResponse(IReadOnlyList<AdminUserDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>One account (<c>GET /api/v1/admin/users/{id}</c>).</summary>
/// <param name="UserId">User id.</param>
public sealed record AdminUserQuery(Guid UserId);

/// <summary>Rules for <see cref="AdminUserQuery"/>.</summary>
public sealed class AdminUserQueryValidator : AbstractValidator<AdminUserQuery>
{
    public AdminUserQueryValidator()
    {
        RuleFor(q => q.UserId).NotEmpty();
    }
}

/// <summary>A new account (<c>POST /api/v1/admin/users</c>).</summary>
/// <param name="Email">E-mail, also the sign-in name (max 256).</param>
/// <param name="DisplayName">Display name (max 80, plain text), or null.</param>
/// <param name="Role">user, pro or premium; admin only for the SuperAdmin. New admins enrol an authenticator at their first sign-in.</param>
/// <param name="Password">
/// The first password: 10–128 characters, checked against the password policy. It is never echoed back, logged or
/// audited; hand it to the person over a secure channel.
/// </param>
/// <param name="ProExpiresAt">For <c>pro</c> and <c>premium</c> only: when the plan ends (UTC, in the future), or null for no expiry.</param>
/// <param name="CountryCode">
/// The account's country (ISO 3166-1 alpha-2), or null. Stored as its profile country and sets its price region once
/// (<c>BG</c> → <c>bulgaria</c>, anything else or none → <c>europe</c>).
/// </param>
public sealed record CreateUserRequest(
    string Email,
    string? DisplayName,
    ManagedRole Role,
    string Password,
    DateTimeOffset? ProExpiresAt,
    string? CountryCode = null)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"CreateUserRequest {{ Role = {Role} }}";
}

/// <summary>Rules for <see cref="CreateUserRequest"/>.</summary>
public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public const int MaxEmailLength = 256;
    public const int MaxDisplayNameLength = 80;
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 128;

    public CreateUserRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(MaxEmailLength).EmailAddress().PlainTextLine();
        RuleFor(r => r.DisplayName).MaximumLength(MaxDisplayNameLength).PlainTextLine().When(r => r.DisplayName is not null);
        RuleFor(r => r.Role).IsInEnum();
        RuleFor(r => r.Password).NotEmpty().MinimumLength(MinPasswordLength).MaximumLength(MaxPasswordLength);
        RuleFor(r => r.ProExpiresAt).Null().When(r => !r.Role.HasPlanExpiry())
            .WithMessage("'proExpiresAt' is only for the pro and premium roles.");
        RuleFor(r => r.CountryCode).Matches(@"\A[A-Za-z]{2}\z").When(r => r.CountryCode is not null)
            .WithMessage("'countryCode' must be an ISO 3166-1 alpha-2 code.");
    }
}

/// <summary>A role change (<c>PUT /api/v1/admin/users/{id}/role</c>).</summary>
/// <param name="Role">user, pro or premium; admin only for the SuperAdmin.</param>
/// <param name="ProExpiresAt">For <c>pro</c> and <c>premium</c> only: when the plan ends (UTC, in the future), or null for no expiry.</param>
public sealed record ChangeUserRoleRequest(ManagedRole Role, DateTimeOffset? ProExpiresAt);

/// <summary>The role change of one account: the route's id and the body.</summary>
/// <param name="UserId">The target account.</param>
/// <param name="Body">The body.</param>
public sealed record ChangeUserRoleCommand(Guid UserId, ChangeUserRoleRequest Body);

/// <summary>Rules for <see cref="ChangeUserRoleCommand"/>.</summary>
public sealed class ChangeUserRoleCommandValidator : AbstractValidator<ChangeUserRoleCommand>
{
    public ChangeUserRoleCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Role).IsInEnum().OverridePropertyName("role").When(c => c.Body is not null);
        RuleFor(c => c.Body.ProExpiresAt).Null().When(c => c.Body is not null && !c.Body.Role.HasPlanExpiry())
            .WithMessage("'proExpiresAt' is only for the pro and premium roles.")
            .OverridePropertyName("proExpiresAt");
    }
}

/// <summary>Shared rules of the user-management handlers.</summary>
internal static class ManagedRoles
{
    public static RoleLevel ToLevel(this ManagedRole role) => role switch
    {
        ManagedRole.User => RoleLevel.User,
        ManagedRole.Pro => RoleLevel.Pro,
        ManagedRole.Premium => RoleLevel.Premium,
        ManagedRole.Admin => RoleLevel.Admin,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown role."),
    };

    /// <summary>True for the paid roles (Pro, Premium), the only ones that carry a <c>proExpiresAt</c>.</summary>
    public static bool HasPlanExpiry(this ManagedRole role) => role is ManagedRole.Pro or ManagedRole.Premium;

    /// <summary>A Pro expiry must lie in the future (400 otherwise); returns it as UTC.</summary>
    public static DateTime? CheckProExpiry(DateTimeOffset? proExpiresAt, DateTimeOffset now)
    {
        if (proExpiresAt is not { } expires)
        {
            return null;
        }

        if (expires <= now)
        {
            throw new ValidationException([new ValidationFailure("proExpiresAt", "'proExpiresAt' must be in the future.")]);
        }

        return expires.UtcDateTime;
    }

    public static string Details(Dictionary<string, object?> details) => JsonSerializer.Serialize(details);

    public static string WireName(this RoleLevel level) => JsonNamingPolicy.CamelCase.ConvertName(level.ToString());
}

/// <summary>
/// Who may act on whom in user management. Admins (and the SuperAdmin) manage accounts below Admin; only the SuperAdmin
/// also manages Admin accounts, restores and erases. Nobody acts on a SuperAdmin account or on their own account.
/// </summary>
public static class UserManagementRules
{
    /// <summary>
    /// The acting user manager (Admin and above, signed in with TOTP) and their level. Guests 401, anyone else 403
    /// (<see cref="AdminAccess.RequireAdmin"/>).
    /// </summary>
    public static (ActorContext Actor, RoleLevel Level) RequireUserManager(this ICurrentUser caller)
    {
        var actor = caller.RequireAdmin();
        return (actor, caller.Level());
    }

    /// <summary>
    /// True when an actor at <paramref name="actorLevel"/> may act on an account at <paramref name="targetLevel"/>:
    /// below Admin for an Admin; below SuperAdmin for the SuperAdmin.
    /// </summary>
    public static bool CanManage(RoleLevel actorLevel, RoleLevel targetLevel) =>
        actorLevel >= RoleLevel.SuperAdmin
            ? targetLevel < RoleLevel.SuperAdmin
            : actorLevel >= RoleLevel.Admin && targetLevel < RoleLevel.Admin;

    /// <summary>True when an actor at <paramref name="actorLevel"/> may give <paramref name="level"/> (Admin needs the SuperAdmin; SuperAdmin nobody).</summary>
    public static bool CanAssign(RoleLevel actorLevel, RoleLevel level) =>
        level < RoleLevel.SuperAdmin
        && (level < RoleLevel.Admin ? actorLevel >= RoleLevel.Admin : actorLevel >= RoleLevel.SuperAdmin);

    /// <summary>
    /// Throws 403 when the actor may not act on <paramref name="target"/>: <c>cannot-manage-self</c> for their own
    /// account, <c>user-not-manageable</c> for an account at or above their reach, and for an Owner (company admin) unless
    /// the actor is the SuperAdmin.
    /// </summary>
    public static void EnsureCanManage(ActorContext actor, RoleLevel actorLevel, ManagedUser target)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(target);
        if (target.Id == actor.ActorId)
        {
            throw new ActionForbiddenException(UserProblemCodes.CannotManageSelf, "Nobody manages their own account here.");
        }

        if (!CanManage(actorLevel, target.Level))
        {
            throw new ActionForbiddenException(UserProblemCodes.UserNotManageable, "This account is above what the caller may manage.");
        }

        // Owners are managed by the SuperAdmin only (organization screens).
        if (target.IsCompanyAdmin && actorLevel < RoleLevel.SuperAdmin)
        {
            throw new ActionForbiddenException(UserProblemCodes.UserNotManageable, "Only the SuperAdmin manages Owners.");
        }
    }

    /// <summary>Throws 403 <c>role-not-assignable</c> when the actor may not give <paramref name="level"/>.</summary>
    public static void EnsureCanAssign(RoleLevel actorLevel, RoleLevel level)
    {
        if (!CanAssign(actorLevel, level))
        {
            throw new ActionForbiddenException(UserProblemCodes.RoleNotAssignable, "The caller may not give this role.");
        }
    }
}

/// <summary>
/// Use case: list and filter accounts. Admin and above (checked again here). <c>status</c> defaults to active accounts.
/// </summary>
public sealed class ListUsersHandler(IUserAdministration users, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminUserListResponse> HandleAsync(AdminUserListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireUserManager();

        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? AdminUserListRequest.DefaultPageSize;
        var text = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();
        var result = await users.ListAsync(
            new ManagedUserQuery(text, request.Role, page, pageSize, request.RequestedPlan, request.Status ?? UserStatusFilter.Active, request.OrganizationId),
            cancellationToken);
        var now = timeProvider.GetUtcNow();
        return new AdminUserListResponse([.. result.Items.Select(u => AdminUserDto.From(u, now))], page, pageSize, result.TotalCount);
    }
}

/// <summary>Use case: one account (active or soft-deleted). Admin and above. Null when it does not exist.</summary>
public sealed class GetUserHandler(IUserAdministration users, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminUserDto?> HandleAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireUserManager();
        var user = await users.FindAsync(query.UserId, cancellationToken);
        return user is null ? null : AdminUserDto.From(user, timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: create an account with a confirmed e-mail. Admins create User, Pro or Premium accounts; the SuperAdmin also
/// Admin accounts (403 <c>role-not-assignable</c> otherwise). A taken e-mail is 409 <c>email-taken</c>; a password the
/// policy rejects is 400 on <c>password</c>. Audited as <c>users.create</c> (role only: never the e-mail or password).
/// </summary>
public sealed class CreateUserHandler(
    IUserAdministration users,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    PlansOptions? plans = null)
{
    public async Task<AdminUserDto> HandleAsync(CreateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (actor, actorLevel) = caller.RequireUserManager();
        var now = timeProvider.GetUtcNow();
        var level = request.Role.ToLevel();
        UserManagementRules.EnsureCanAssign(actorLevel, level);
        var proExpiresAt = ManagedRoles.CheckProExpiry(request.ProExpiresAt, now);
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim();
        var country = PriceRegions.NormalizeCountry(request.CountryCode);
        var region = (plans ?? new PlansOptions()).RegionForCountry(country);

        var result = await users.CreateAsync(
            new NewManagedUser(
                request.Email.Trim(),
                displayName,
                level,
                request.Password,
                proExpiresAt,
                CreatedBy: actor.ActorId,
                CountryCode: country,
                PriceRegion: region),
            cancellationToken);

        switch (result.Failure)
        {
            case CreateUserFailure.EmailTaken:
                throw new StateConflictException(UserProblemCodes.EmailTaken, "The e-mail is already used.");
            case CreateUserFailure.InvalidPassword:
                throw new ValidationException(
                    result.ErrorCodes.Select(code => new ValidationFailure("password", $"The password does not meet the password rules ({code}).")));
            case CreateUserFailure.InvalidEmail:
                throw new ValidationException([new ValidationFailure("email", "The e-mail cannot be used as a sign-in name.")]);
        }

        var user = result.User ?? throw new InvalidOperationException("The account was not created.");
        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.UserCreated,
                "User",
                user.Id.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["role"] = level.WireName(),
                    ["proExpiresAt"] = Utc.From(proExpiresAt),
                    ["priceRegion"] = region.WireName(),
                })),
            cancellationToken);

        return AdminUserDto.From(user, now);
    }
}

/// <summary>
/// Use case: change an account's role (User, Pro, Premium, Admin) and plan expiry. Admin and above.
/// <list type="bullet">
/// <item>Target rules (<see cref="UserManagementRules"/>): nobody changes their own role (403 <c>cannot-manage-self</c>);
/// an Admin changes only accounts below Admin and the SuperAdmin also Admin accounts, never a SuperAdmin (403
/// <c>user-not-manageable</c>); only the SuperAdmin gives <c>admin</c> (403 <c>role-not-assignable</c>).</item>
/// <item>Unknown account: 404. A soft-deleted account: 409 <c>user-deleted</c> (restore it first).</item>
/// <item>A company member (an account with an organization) never gets <c>admin</c> (409
/// <c>company-member-not-promotable</c>) nor a <c>proExpiresAt</c> (400): its plan has no expiry. An Owner (company admin)
/// is managed by the SuperAdmin only (403 <c>user-not-manageable</c> for an Admin).</item>
/// <item>The stored roles become <see cref="Roles.StoredRolesFor"/> of the new level; <c>proExpiresAt</c> is kept only
/// for the paid levels (Pro, Premium: <see cref="PlanLevels.HasPlanExpiry"/>).</item>
/// <item>Every session of the account ends (refresh tokens revoked, access tokens rejected at once), so the next
/// sign-in carries the new role.</item>
/// <item>Granting <c>pro</c> or <c>premium</c> to an account with a pending plan request clears the request; without a
/// <c>proExpiresAt</c> the requested period applies (+1 month for a monthly plan, +1 year for a yearly one).</item>
/// <item>An account whose plan comes from a running subscription: 409 <c>plan-managed-by-subscription</c> (end it first,
/// e.g. a refund with <c>endAccess</c>). The company's Business subscription counts for the Owner who holds it, never for
/// somebody who is not an Owner any more.</item>
/// <item>Audited as <c>auth.role-changed</c> with the levels before and after.</item>
/// </list>
/// </summary>
public sealed class ChangeUserRoleHandler(
    IUserAdministration users,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    IBillingStore? billing = null)
{
    public async Task<AdminUserDto> HandleAsync(ChangeUserRoleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (actor, actorLevel) = caller.RequireUserManager();
        if (command.UserId == actor.ActorId)
        {
            throw new ActionForbiddenException(UserProblemCodes.CannotManageSelf, "Nobody changes their own role.");
        }

        var now = timeProvider.GetUtcNow();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        UserManagementRules.EnsureCanManage(actor, actorLevel, target);

        var level = command.Body.Role.ToLevel();
        UserManagementRules.EnsureCanAssign(actorLevel, level);
        if (target.IsDeleted)
        {
            throw new StateConflictException(UserProblemCodes.UserDeleted, "The account is soft-deleted.");
        }

        // A plan paid through a running subscription is the provider's: ending it is a refund with endAccess (or the
        // customer's cancel / withdrawal), never a hand-made role change that the next webhook would undo. A prepaid year
        // that is over by the clock no longer runs, even before the billing job records it.
        if (billing is not null
            && await RunningSubscriptionAsync(billing, target, cancellationToken) is { } running
            && !Billing.PrepaidYears.IsOver(running, now.UtcDateTime))
        {
            throw new StateConflictException(Billing.BillingProblemCodes.PlanManagedBySubscription, "The account's plan is managed by its subscription.");
        }

        // A company member stays at User, Pro or Premium, without an expiry, while it is in the company.
        if (target.IsOrganizationMember && level >= RoleLevel.Admin)
        {
            throw new StateConflictException(UserProblemCodes.CompanyMemberNotPromotable, "A company member cannot be given an Admin role.");
        }

        if (target.IsOrganizationMember && command.Body.ProExpiresAt is not null)
        {
            throw new ValidationException([new ValidationFailure("proExpiresAt", "A company member's plan has no expiry.")]);
        }

        var proExpiresAt = ManagedRoles.CheckProExpiry(command.Body.ProExpiresAt, now);

        // Granting a paid level (Pro or Premium) answers a pending request: it is cleared, and without an explicit expiry
        // the requested period (+1 month or +1 year from now) is used (never for a company member: no expiry).
        var grantsPlan = PlanLevels.HasPlanExpiry(level);
        var grantsRequest = grantsPlan && target.RequestedPlan != Domain.Users.RequestedPlan.None;
        if (grantsRequest && proExpiresAt is null && !target.IsOrganizationMember)
        {
            proExpiresAt = target.RequestedPlan.DefaultProExpiry(now)?.UtcDateTime;
        }

        var updated = await users.SetRoleAsync(command.UserId, level, proExpiresAt, clearPlanRequest: grantsPlan, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());

        var ended = await EndAllSessionsAsync(refreshTokens, sessions, command.UserId, now.UtcDateTime, cancellationToken);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.RoleChanged,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["from"] = target.Level.WireName(),
                    ["to"] = level.WireName(),
                    ["proExpiresAtBefore"] = Utc.From(target.ProExpiresAt),
                    ["proExpiresAt"] = Utc.From(proExpiresAt),
                    ["grantedPlanRequest"] = grantsRequest
                        ? JsonNamingPolicy.CamelCase.ConvertName(target.RequestedPlan.ToString())
                        : null,
                    ["sessionsEnded"] = ended,
                })),
            cancellationToken);

        return AdminUserDto.From(updated, now);
    }

    /// <summary>
    /// The running subscription that decides the account's plan, or null. A company's Business subscription that a former Owner
    /// still holds (nobody was left to take it) does not: they are an ordinary user of the company now.
    /// </summary>
    private static async Task<Domain.Billing.Subscription?> RunningSubscriptionAsync(
        IBillingStore billing, ManagedUser target, CancellationToken cancellationToken)
    {
        var running = await billing.FindCurrentSubscriptionAsync(target.Id, cancellationToken);
        return running?.OrganizationId is null || target.IsCompanyAdmin
            ? running
            : (await billing.ListSubscriptionsAsync(target.Id, cancellationToken))
                .FirstOrDefault(s => s.OrganizationId is null && Billing.BillingPlans.IsRunning(s.Status));
    }

    /// <summary>Ends every session of the account (refresh tokens revoked, access tokens rejected at once); returns how many.</summary>
    internal static async Task<int> EndAllSessionsAsync(
        IRefreshTokenStore refreshTokens,
        ISessionActivity sessions,
        Guid userId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var families = await refreshTokens.RevokeAllForUserAsync(userId, cancellationToken);
        foreach (var family in families)
        {
            sessions.End(family, nowUtc);
        }

        return families.Count;
    }
}

/// <summary>An account to soft-delete, restore or erase (<c>/api/v1/admin/users/{id}</c>, <c>.../restore</c>, <c>.../permanent</c>).</summary>
/// <param name="UserId">The target account.</param>
public sealed record UserActionCommand(Guid UserId);

/// <summary>Rules for <see cref="UserActionCommand"/>.</summary>
public sealed class UserActionCommandValidator : AbstractValidator<UserActionCommand>
{
    public UserActionCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
    }
}

/// <summary>An account change that can take away or bring back an Owner of a company.</summary>
internal static class OwnedCompany
{
    /// <summary>
    /// Runs <paramref name="change"/> and then sees to it that a live Owner holds the company's Business subscription, both while
    /// the webhooks of the company's provider customer wait. For anybody but an Owner it just runs the change.
    /// </summary>
    public static async Task<ManagedUser?> ChangeAsync(
        Billing.BusinessHolderSync holders, ManagedUser target, Func<CancellationToken, Task<ManagedUser?>> change, CancellationToken cancellationToken)
    {
        if (!target.IsCompanyAdmin || target.OrganizationId is not { } organizationId)
        {
            return await change(cancellationToken);
        }

        return await holders.RunExclusiveAsync(
            organizationId,
            async ct =>
            {
                var changed = await change(ct);
                _ = await holders.EnsureAsync(organizationId, CancellationToken.None); // the change is saved: finish
                return changed;
            },
            cancellationToken);
    }
}

/// <summary>
/// Use case: soft-delete an account. Admin and above, with the target rules of <see cref="UserManagementRules"/> (an
/// Admin deletes accounts below Admin; the SuperAdmin also Admin accounts; never a SuperAdmin or oneself). The account
/// keeps its data but can no longer sign in by any path (it is locked until <see cref="DateTimeOffset.MaxValue"/>, the
/// "disabled account" rule) and every session ends at once. Idempotent: deleting a deleted account changes nothing (and
/// writes no audit row). Unknown account: 404. Audited as <c>users.soft-delete</c>. The votes of a deleted account stop
/// counting, so the in-memory rating totals are reloaded.
/// <para>
/// A personal plan that renews is stopped first (<see cref="Billing.AccountRenewals"/>; when the payment provider fails, nothing is
/// deleted), and the user is told by e-mail. A repeat for a deleted account stops what still renews, without an e-mail.
/// </para>
/// <para>
/// An Owner of a company: 409 <c>last-owner-with-subscription</c> when nobody would be left while the company's Business
/// subscription runs; else the subscription moves to a live Owner (<see cref="Billing.BusinessHolderSync"/>). The users the Owner
/// has stay theirs, because the account can be restored.
/// </para>
/// </summary>
public sealed class SoftDeleteUserHandler(
    IUserAdministration users,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    Billing.BusinessHolderSync holders,
    Billing.AccountRenewals renewals,
    RecipeTotalsReloader? totals = null)
{
    public async Task HandleAsync(UserActionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (actor, actorLevel) = caller.RequireUserManager();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        UserManagementRules.EnsureCanManage(actor, actorLevel, target);

        // Not inside the change below: both take a customer lock, and two of them must not nest.
        var stopped = await renewals.StopAsync(command.UserId, actor.ActorId, actor.Ip, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        _ = await OwnedCompany.ChangeAsync(
                holders, target, ct => users.SoftDeleteAsync(command.UserId, actor.ActorId, now, ct), cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());

        var ended = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, command.UserId, now, cancellationToken);
        if (totals is not null)
        {
            await totals.ReloadAsync();
        }

        if (target.IsDeleted)
        {
            return;
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.UserSoftDeleted,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["role"] = target.Level.WireName(),
                    ["sessionsEnded"] = ended,
                })),
            cancellationToken);
        await renewals.NotifyAsync(stopped, cancellationToken);
    }
}

/// <summary>
/// Use case: restore a soft-deleted account (it can sign in again). SuperAdmin only, never on a SuperAdmin or oneself.
/// Idempotent: an active account is returned unchanged (no audit row). Unknown account: 404. Audited as
/// <c>users.restore</c>. The account's votes count again, so the in-memory rating totals are reloaded. A restored Owner takes
/// the company's Business subscription back when no live Owner holds it. A personal plan whose renewal the deletion stopped runs
/// until the end of the paid period; the customer can turn the renewal back on. Returns the account.
/// </summary>
public sealed class RestoreUserHandler(
    IUserAdministration users,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    Billing.BusinessHolderSync holders,
    RecipeTotalsReloader? totals = null)
{
    public async Task<AdminUserDto> HandleAsync(UserActionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        UserManagementRules.EnsureCanManage(actor, RoleLevel.SuperAdmin, target);

        var now = timeProvider.GetUtcNow();
        if (!target.IsDeleted)
        {
            return AdminUserDto.From(target, now);
        }

        var restored = await OwnedCompany.ChangeAsync(holders, target, ct => users.RestoreAsync(command.UserId, ct), cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        if (totals is not null)
        {
            await totals.ReloadAsync();
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.UserRestored,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["role"] = target.Level.WireName(),
                })),
            cancellationToken);

        return AdminUserDto.From(restored, now);
    }
}

/// <summary>
/// Use case: permanently erase a soft-deleted account. SuperAdmin only, never on a SuperAdmin or oneself.
/// <list type="bullet">
/// <item>Unknown account: 404. Not soft-deleted: 409 <c>user-not-deleted</c>. Review history (approval batches): 409
/// <c>user-has-admin-history</c>. The company's Business subscription runs and no live Owner is there to take it: 409
/// <c>last-owner-with-subscription</c>. Nothing is erased in those cases.</item>
/// <item>A personal plan that still renews is stopped first (<see cref="Billing.AccountRenewals"/>, without an e-mail); when the
/// payment provider fails, nothing is erased. The billing rows stay.</item>
/// <item>An Owner's (or former Owner's) Business subscription rows move to a live Owner first, so the company's billing does
/// not go with the person; the users they still had become the longest-serving Owner's in the erase itself.</item>
/// <item>In one transaction (<see cref="IUserAdministration.EraseAsync"/>): public recipes the user wrote stay without an
/// author, their other recipes go, and the account with everything it owns is deleted.</item>
/// <item>After the commit the avatar and the deleted recipes' photos are removed from storage (best effort: a file
/// left behind is unreachable, its key random).</item>
/// <item>The in-memory rating totals and comment counts are reloaded (the erase deletes votes and recipes).</item>
/// <item>Apple's sign-in is revoked at Apple when its token is still stored (best effort).</item>
/// <item>Audited as <c>users.erase</c> with the level and counts only (the target id stays as the entity id; no
/// e-mail, name or other personal data).</item>
/// </list>
/// </summary>
public sealed partial class EraseUserHandler(
    IUserAdministration users,
    Abstractions.Storage.IImageStore images,
    IAuditLogWriter audit,
    ICurrentUser caller,
    Microsoft.Extensions.Logging.ILogger<EraseUserHandler> logger,
    Billing.BusinessHolderSync holders,
    FridgeFork.Application.Users.Logins.ExternalGrants grants,
    Billing.AccountRenewals renewals,
    RecipeTotalsReloader? totals = null)
{
    public async Task HandleAsync(UserActionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        UserManagementRules.EnsureCanManage(actor, RoleLevel.SuperAdmin, target);
        if (!target.IsDeleted)
        {
            throw new StateConflictException(UserProblemCodes.UserNotDeleted, "Only a soft-deleted account can be erased.");
        }

        _ = await renewals.StopAsync(command.UserId, actor.ActorId, actor.Ip, cancellationToken);
        if (target.OrganizationId is { } organizationId)
        {
            _ = await holders.RunExclusiveAsync(organizationId, ct => holders.EnsureAsync(organizationId, ct), cancellationToken);
        }

        // Read first: the erase deletes the account's stored provider tokens.
        var storedGrants = await grants.ReadAsync(command.UserId, provider: null, cancellationToken);
        var result = await users.EraseAsync(command.UserId, cancellationToken);
        switch (result.Outcome)
        {
            case EraseUserOutcome.NotFound:
                throw new EntityNotFoundException("User", command.UserId.ToString());
            case EraseUserOutcome.NotDeleted:
                throw new StateConflictException(UserProblemCodes.UserNotDeleted, "Only a soft-deleted account can be erased.");
            case EraseUserOutcome.HasAdminHistory:
                throw new StateConflictException(UserProblemCodes.UserHasAdminHistory, "The account has review history.");
        }

        // The erase is committed: from here on nothing may undo it, so the client's cancellation no longer applies.
        if (totals is not null)
        {
            await totals.ReloadAsync();
        }

        var filesDeleted = 0;
        foreach (var key in result.StorageKeys.Distinct(StringComparer.Ordinal))
        {
            try
            {
                await images.DeleteAsync(key, CancellationToken.None);
                filesDeleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An orphaned file is harmless: its key is random and no longer referenced.
                LogFileDeleteFailed(logger, ex.GetType().Name);
            }
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.UserErased,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                ManagedRoles.Details(new(StringComparer.Ordinal)
                {
                    ["role"] = target.Level.WireName(),
                    ["recipesAnonymised"] = result.RecipesAnonymised,
                    ["recipesDeleted"] = result.RecipesDeleted,
                    ["filesDeleted"] = filesDeleted,
                })),
            CancellationToken.None);

        await grants.RevokeAsync(storedGrants);
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "A file of an erased account could not be deleted ({ExceptionType})")]
    private static partial void LogFileDeleteFailed(Microsoft.Extensions.Logging.ILogger logger, string exceptionType);
}
