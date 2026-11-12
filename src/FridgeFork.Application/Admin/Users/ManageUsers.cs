using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Users;

/// <summary>
/// A role the SuperAdmin can give through the API. SuperAdmin is not one of them: it is created only with the
/// importer (<c>create-admin --role SuperAdmin</c>).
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
public sealed record AdminUserListRequest(string? Q, RoleLevel? Role, int? Page, int? PageSize, PlanRequestFilter? RequestedPlan = null)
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
    }
}

/// <summary>An account in user management.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="RoleLevel">
/// The stored level. A Pro or Premium account whose <c>proExpiresAt</c> has passed is still <c>pro</c> / <c>premium</c>
/// here but gets User features.
/// </param>
/// <param name="ProExpiresAt">When the paid plan (Pro or Premium) ends (UTC), or null (no expiry, or not a paid plan).</param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled (Admins enrol at their first sign-in).</param>
/// <param name="CreatedAt">Created (UTC).</param>
/// <param name="LockedOut">Locked out right now (too many failed sign-ins).</param>
/// <param name="RequestedPlan">
/// A pending plan request (<c>none</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c>, <c>premiumYearly</c>):
/// grant it with <c>PUT /admin/users/{id}/role</c> (<c>pro</c> or <c>premium</c>).
/// </param>
/// <param name="PlanRequestedAt">When the plan request was made (UTC), or null.</param>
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
    DateTimeOffset? PlanRequestedAt)
{
    public static AdminUserDto From(ManagedUser user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new AdminUserDto(
            user.Id,
            user.Email,
            user.DisplayName,
            user.Level,
            Utc.From(user.ProExpiresAt),
            user.TwoFactorEnabled,
            Utc.From(user.CreatedAt),
            user.LockoutEnd > now,
            user.RequestedPlan,
            Utc.From(user.PlanRequestedAt));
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
/// <param name="Role">user, pro, premium or admin. New admins enrol an authenticator at their first sign-in.</param>
/// <param name="Password">
/// The first password: 10–128 characters, checked against the password policy. It is never echoed back, logged or
/// audited; hand it to the person over a secure channel.
/// </param>
/// <param name="ProExpiresAt">For <c>pro</c> and <c>premium</c> only: when the plan ends (UTC, in the future), or null for no expiry.</param>
public sealed record CreateUserRequest(string Email, string? DisplayName, ManagedRole Role, string Password, DateTimeOffset? ProExpiresAt)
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
    }
}

/// <summary>A role change (<c>PUT /api/v1/admin/users/{id}/role</c>).</summary>
/// <param name="Role">user, pro, premium or admin.</param>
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

/// <summary>Use case: list and filter accounts. SuperAdmin only (checked again here).</summary>
public sealed class ListUsersHandler(IUserAdministration users, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminUserListResponse> HandleAsync(AdminUserListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireSuperAdmin();

        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? AdminUserListRequest.DefaultPageSize;
        var text = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();
        var result = await users.ListAsync(new ManagedUserQuery(text, request.Role, page, pageSize, request.RequestedPlan), cancellationToken);
        var now = timeProvider.GetUtcNow();
        return new AdminUserListResponse([.. result.Items.Select(u => AdminUserDto.From(u, now))], page, pageSize, result.TotalCount);
    }
}

/// <summary>Use case: one account. SuperAdmin only. Null when it does not exist.</summary>
public sealed class GetUserHandler(IUserAdministration users, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminUserDto?> HandleAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireSuperAdmin();
        var user = await users.FindAsync(query.UserId, cancellationToken);
        return user is null ? null : AdminUserDto.From(user, timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: create a User, Pro, Premium or Admin account with a confirmed e-mail. SuperAdmin only. A taken e-mail is 409
/// <c>email-taken</c>; a password the policy rejects is 400 on <c>password</c>. Audited as <c>users.create</c> (role
/// only: never the e-mail or password).
/// </summary>
public sealed class CreateUserHandler(IUserAdministration users, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AdminUserDto> HandleAsync(CreateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        var now = timeProvider.GetUtcNow();
        var level = request.Role.ToLevel();
        var proExpiresAt = ManagedRoles.CheckProExpiry(request.ProExpiresAt, now);
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim();

        var result = await users.CreateAsync(
            new NewManagedUser(request.Email.Trim(), displayName, level, request.Password, proExpiresAt),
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
                })),
            cancellationToken);

        return AdminUserDto.From(user, now);
    }
}

/// <summary>
/// Use case: change an account's role (User, Pro, Premium, Admin) and plan expiry. SuperAdmin only.
/// <list type="bullet">
/// <item>Nobody changes their own role, and SuperAdmin accounts cannot be changed through the API: 403.</item>
/// <item>Unknown account: 404.</item>
/// <item>The stored roles become <see cref="Roles.StoredRolesFor"/> of the new level; <c>proExpiresAt</c> is kept only
/// for the paid levels (Pro, Premium: <see cref="PlanLevels.HasPlanExpiry"/>).</item>
/// <item>Every session of the account ends (refresh tokens revoked, access tokens rejected at once), so the next
/// sign-in carries the new role.</item>
/// <item>Granting <c>pro</c> or <c>premium</c> to an account with a pending plan request clears the request; without a
/// <c>proExpiresAt</c> the requested period applies (+1 month for a monthly plan, +1 year for a yearly one).</item>
/// <item>Audited as <c>auth.role-changed</c> with the levels before and after.</item>
/// </list>
/// </summary>
public sealed class ChangeUserRoleHandler(
    IUserAdministration users,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AdminUserDto> HandleAsync(ChangeUserRoleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        if (command.UserId == actor.ActorId)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        var now = timeProvider.GetUtcNow();
        var target = await users.FindAsync(command.UserId, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        if (target.Level >= RoleLevel.SuperAdmin)
        {
            throw new AccessDeniedException(isAuthenticated: true);
        }

        var level = command.Body.Role.ToLevel();
        var proExpiresAt = ManagedRoles.CheckProExpiry(command.Body.ProExpiresAt, now);

        // Granting a paid level (Pro or Premium) answers a pending request: it is cleared, and without an explicit expiry
        // the requested period (+1 month or +1 year from now) is used.
        var grantsPlan = PlanLevels.HasPlanExpiry(level);
        var grantsRequest = grantsPlan && target.RequestedPlan != Domain.Users.RequestedPlan.None;
        if (grantsRequest && proExpiresAt is null)
        {
            proExpiresAt = target.RequestedPlan.DefaultProExpiry(now)?.UtcDateTime;
        }

        var updated = await users.SetRoleAsync(command.UserId, level, proExpiresAt, clearPlanRequest: grantsPlan, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());

        var families = await refreshTokens.RevokeAllForUserAsync(command.UserId, cancellationToken);
        foreach (var family in families)
        {
            sessions.End(family, now.UtcDateTime);
        }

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
                    ["sessionsEnded"] = families.Count,
                })),
            cancellationToken);

        return AdminUserDto.From(updated, now);
    }
}
