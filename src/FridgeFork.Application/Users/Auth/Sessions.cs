using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>Refresh input: the raw refresh token from the <c>ff_refresh</c> cookie (<c>POST /api/v1/auth/refresh</c>).</summary>
/// <param name="Token">The cookie value.</param>
public sealed record RefreshSessionCommand(string Token);

/// <summary>Rules for <see cref="RefreshSessionCommand"/>.</summary>
public sealed class RefreshSessionCommandValidator : AbstractValidator<RefreshSessionCommand>
{
    public const int MaxTokenLength = 256;

    public RefreshSessionCommandValidator()
    {
        RuleFor(c => c.Token).NotEmpty().MaximumLength(MaxTokenLength);
    }
}

/// <summary>
/// Use case: rotate the refresh token and issue a new access token.
/// <list type="bullet">
/// <item>Unknown, revoked or expired token: <see cref="AuthFailure.SessionExpired"/>.</item>
/// <item>A token that was just replaced (<see cref="AuthSettings.RefreshReuseGrace"/>) while its successor is still unused:
/// the browser probably never stored the new cookie (an interrupted page load, two parallel refreshes). It gets another
/// token of the same family and <c>auth.refresh-grace</c> is audited. Never for admins.</item>
/// <item>Any other replaced token (reuse, i.e. a stolen copy): the whole family is revoked, <c>auth.refresh-reuse</c> is
/// audited with the reason, <see cref="AuthFailure.SessionExpired"/>.</item>
/// <item>Admins: the session must have seen a request in the last 30 minutes (<see cref="ISessionActivity"/>, falling
/// back to when the current token was issued after a restart); otherwise the family is revoked and <c>auth.session-idle-expired</c>
/// is audited. An admin without working 2FA has no valid session.</item>
/// <item>Deleted or disabled accounts (locked out for longer than a failed-login lockout) lose the session.</item>
/// </list>
/// </summary>
public sealed class RefreshSessionHandler(
    IRefreshTokenStore refreshTokens,
    IUserAccounts accounts,
    AuthSessionIssuer sessions,
    ISessionActivity activity,
    AuthSettings settings,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<SessionResponse>> HandleAsync(RefreshSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var expired = AuthResult<SessionResponse>.Fail(AuthFailure.SessionExpired);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var current = await refreshTokens.FindAsync(command.Token, cancellationToken);
        if (current is null)
        {
            return expired;
        }

        if (!current.IsReplaced && (current.IsRevoked || current.ExpiresAt <= now))
        {
            return expired;
        }

        var user = await accounts.FindByIdAsync(current.UserId, cancellationToken);
        if (current.IsReplaced)
        {
            return await ContinueReplacedAsync(command, current, user, cancellationToken);
        }

        if (user is null || IsDisabled(user))
        {
            await EndAsync(current, null, now, cancellationToken);
            return expired;
        }

        if (user.IsInRole(Roles.Admin))
        {
            if (!user.UsesAuthenticator)
            {
                await EndAsync(current, null, now, cancellationToken);
                return expired;
            }

            // Requests touch the session (bearer validation); rotations do not. After a restart nothing is tracked, so the
            // current token's issue time stands in for the last activity and is carried forward.
            var tracked = activity.LastActivity(current.FamilyId);
            var lastActivity = tracked ?? current.CreatedAt;
            if (now - lastActivity > settings.AdminIdleTimeout)
            {
                await EndAsync(current, AuditActions.SessionIdleExpired, now, cancellationToken);
                return expired;
            }

            if (tracked is null)
            {
                activity.Touch(current.FamilyId, lastActivity);
            }
        }

        var rotated = await sessions.ContinueAsync(user, current, cancellationToken);
        if (rotated is not null)
        {
            return rotated;
        }

        // Another request replaced (or revoked) this token first: decide again, once, on its new state.
        var latest = await refreshTokens.FindAsync(command.Token, cancellationToken) ?? current;
        return await ContinueReplacedAsync(command, latest, user, cancellationToken);
    }

    /// <summary>A replaced token: one more token within the grace window, otherwise reuse (the session ends).</summary>
    private async Task<AuthResult<SessionResponse>> ContinueReplacedAsync(
        RefreshSessionCommand command, RefreshTokenRecord token, UserAccount? user, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var reason = ReuseReason(token, user, now);
        if (reason is null && user is not null)
        {
            // The store checks the token and its successor again under its lock.
            if (await sessions.ContinueAsync(user, token, cancellationToken) is { } continued)
            {
                var seconds = token.LastUsedAt is { } replacedAt ? (int)Math.Max(0, (now - replacedAt).TotalSeconds) : 0;
                await AuthAudit.WriteAsync(
                    audit, caller, AuditActions.RefreshGrace, token.UserId, null, cancellationToken, secondsSinceReplacement: seconds);
                return continued;
            }

            // Refused under the lock: the successor was used, unless the token itself changed in the meantime.
            now = timeProvider.GetUtcNow().UtcDateTime;
            token = await refreshTokens.FindAsync(command.Token, cancellationToken) ?? token;
            reason = ReuseReason(token, user, now) ?? "successor-used";
        }

        await EndAsync(token, AuditActions.RefreshReuse, now, cancellationToken, reason);
        return AuthResult<SessionResponse>.Fail(AuthFailure.SessionExpired);
    }

    private async Task EndAsync(
        RefreshTokenRecord token, string? auditAction, DateTime now, CancellationToken cancellationToken, string? reason = null)
    {
        await refreshTokens.RevokeFamilyAsync(token.FamilyId, cancellationToken);
        activity.End(token.FamilyId, now);
        if (auditAction is not null)
        {
            await AuthAudit.WriteAsync(audit, caller, auditAction, token.UserId, reason, cancellationToken);
        }
    }

    /// <summary>
    /// Why a replaced token gets no grace (the <c>reason</c> of <c>auth.refresh-reuse</c>), or null when only its successor
    /// is left to check, which the store does.
    /// </summary>
    private string? ReuseReason(RefreshTokenRecord token, UserAccount? user, DateTime now) => token switch
    {
        { IsRevoked: true } => "revoked",
        _ when user?.IsInRole(Roles.Admin) == true => "admin",
        // Replaced without being used: another token of the family was used first.
        { LastUsedAt: null } => "superseded",
        _ when settings.RefreshReuseGrace <= TimeSpan.Zero => "grace-off",
        _ when now - token.LastUsedAt > settings.RefreshReuseGrace || token.ExpiresAt <= now => "window-expired",
        _ when user is null || IsDisabled(user) => "account-disabled",
        _ => null,
    };

    // A failed-login throttle (at most MaxLockoutDuration from now) only blocks new sign-ins: otherwise anyone could
    // sign a user out by failing logins on purpose. A lockout beyond that is a deliberate disable, and it ends the session.
    private bool IsDisabled(UserAccount user) => user.LockoutEnd > timeProvider.GetUtcNow() + settings.MaxLockoutDuration;
}

/// <summary>
/// Use case: sign out. Revokes the caller's refresh-token family (from the access token's <c>sid</c>) and ends the
/// session in memory, so its access tokens stop working at once. Audits <c>auth.logout</c>. Idempotent: a guest (or an
/// expired access token) changes nothing; the endpoint clears the refresh cookie either way.
/// </summary>
public sealed class LogoutHandler(
    IRefreshTokenStore refreshTokens,
    ISessionActivity activity,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        if (!caller.IsAuthenticated || caller.UserId is null)
        {
            return;
        }

        if (caller.SessionId is { } sessionId)
        {
            await refreshTokens.RevokeFamilyAsync(sessionId, cancellationToken);
            activity.End(sessionId, timeProvider.GetUtcNow().UtcDateTime);
        }

        await AuthAudit.WriteAsync(audit, caller, AuditActions.Logout, caller.UserId, null, cancellationToken);
    }
}

/// <summary>Use case: the signed-in user (<c>GET /api/v1/me</c>). Guests get 401.</summary>
public sealed class GetCurrentUserHandler(
    IUserAccounts accounts,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    public async Task<CurrentUserDto> HandleAsync(CancellationToken cancellationToken)
    {
        if (!caller.IsAuthenticated || caller.UserId is not { } userId)
        {
            throw new AccessDeniedException(isAuthenticated: false);
        }

        var user = await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);
        return CurrentUserDto.From(user, limits, snapFridge, shoppingBasket, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
    }
}
