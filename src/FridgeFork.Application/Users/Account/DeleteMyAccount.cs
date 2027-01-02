using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Application.Users.Security;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Account;

/// <summary>Delete my account (<c>DELETE /api/v1/me</c>).</summary>
/// <param name="Password">
/// The current password; required when the account has one (<c>hasPassword</c>). Accounts without one (an external
/// provider only) send nothing but must have signed in within the last 10 minutes (403 <c>reauthentication-required</c> otherwise).
/// </param>
public sealed record DeleteMyAccountRequest(string? Password)
{
    public override string ToString() => "DeleteMyAccountRequest { }";
}

/// <summary>Rules for <see cref="DeleteMyAccountRequest"/> (whether a password is needed depends on the account: the handler checks it).</summary>
public sealed class DeleteMyAccountRequestValidator : AbstractValidator<DeleteMyAccountRequest>
{
    public DeleteMyAccountRequestValidator()
    {
        RuleFor(r => r.Password).MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}

/// <summary>
/// Use case: a user deletes their own account. Signed-in User, Pro and Premium accounts; Admin and above get 403
/// <c>account-not-deletable</c>. An Owner also gets 403 <c>account-not-deletable</c> (the SuperAdmin revokes the
/// role first). Proves who is asking first (<see cref="SecuritySteps.ReauthenticateAsync"/>: the password,
/// counted toward the sign-in throttle when wrong, or a recent sign-in for accounts without one). Then, like an admin's
/// soft delete: the account is soft-deleted through <see cref="IUserAdministration.SoftDeleteAsync"/> with
/// <c>DeletedBy</c> = the user (locked for good, kept for a SuperAdmin restore or erase), <b>every</b> session ends at
/// once (this one too), and <see cref="AuditActions.UserSelfDeleted"/> is audited (level and sessions ended only).
/// Content effects follow from the soft delete: public recipes stay listed without a byline, and the user's recipes waiting
/// for approval leave the admin queue; the user's votes stop counting, so the in-memory rating totals are reloaded.
/// A plan that renews is stopped first (<see cref="AccountRenewals"/>; when the payment provider fails, nothing is deleted), and the
/// user is told by e-mail. After the commit Apple's sign-in is revoked at Apple (<see cref="ExternalGrants"/>); when that fails
/// the token stays stored and the erase tries again. Returns null on success, or the credential failure to answer.
/// </summary>
public sealed class DeleteMyAccountHandler(
    IUserAccounts accounts,
    IUserAdministration users,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider,
    ExternalGrants grants,
    AccountRenewals renewals,
    RecipeTotalsReloader? totals = null)
{
    public async Task<(AuthFailure Failure, DateTimeOffset? LockoutEnd)?> HandleAsync(DeleteMyAccountRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (user.Level >= RoleLevel.Admin)
        {
            throw new ActionForbiddenException(ForbiddenCodes.AccountNotDeletable, "Admin accounts cannot delete themselves.");
        }

        // An Owner is managed by the SuperAdmin (revoke the role first): 403, like an Admin.
        if (user.IsCompanyAdmin)
        {
            throw new ActionForbiddenException(ForbiddenCodes.AccountNotDeletable, "An Owner cannot delete their own account.");
        }

        var proof = await SecuritySteps.ReauthenticateAsync(
            accounts, refreshTokens, audit, caller, settings, timeProvider, user, request.Password, cancellationToken);
        if (proof is { } failure)
        {
            return failure;
        }

        var storedGrants = await grants.ReadAsync(user.Id, provider: null, cancellationToken);
        var stopped = await renewals.StopAsync(user.Id, user.Id, caller.IpAddress, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        _ = await users.SoftDeleteAsync(user.Id, user.Id, now, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);
        var ended = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, user.Id, now, cancellationToken);
        if (totals is not null)
        {
            await totals.ReloadAsync();
        }

        await SecuritySteps.AuditAsync(
            audit,
            caller,
            AuditActions.UserSelfDeleted,
            user.Id,
            new(StringComparer.Ordinal) { ["role"] = user.Level.WireName(), ["sessionsEnded"] = ended },
            cancellationToken);
        await grants.RevokeAsync(storedGrants);
        await renewals.NotifyAsync(stopped, cancellationToken);
        return null;
    }
}
