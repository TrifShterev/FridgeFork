using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>The signed-in user, as the web app shows it.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Roles">Role names ("User", "Admin").</param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled.</param>
public sealed record CurrentUserDto(Guid Id, string Email, string? DisplayName, IReadOnlyList<string> Roles, bool TwoFactorEnabled)
{
    public static CurrentUserDto From(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new CurrentUserDto(account.Id, account.Email, account.DisplayName, account.Roles, account.TwoFactorEnabled);
    }
}

/// <summary>
/// A signed-in session. The access token goes in the <c>Authorization: Bearer</c> header and is kept in memory only;
/// the refresh token travels in the HttpOnly <c>ff_refresh</c> cookie (path <c>/api/v1/auth/refresh</c>), never in JSON.
/// </summary>
/// <param name="AccessToken">JWT access token (15 minutes).</param>
/// <param name="ExpiresAt">When the access token expires (UTC).</param>
/// <param name="IdleTimeoutMinutes">Admin sessions: minutes without a request after which the session ends (30); null for users.</param>
/// <param name="User">The signed-in user.</param>
public sealed record SessionResponse(string AccessToken, DateTimeOffset ExpiresAt, int? IdleTimeoutMinutes, CurrentUserDto User);

/// <summary>The step a sign-in reached.</summary>
public enum LoginStatus
{
    /// <summary>Signed in: <c>session</c> is set and the refresh cookie was sent.</summary>
    SignedIn = 0,

    /// <summary>Send a TOTP code with <c>challenge.token</c> to <c>POST /auth/login/2fa</c>.</summary>
    TwoFactorRequired = 1,

    /// <summary>An admin without an authenticator: enrol with <c>challenge.token</c> (<c>POST /auth/2fa/enrol/start</c>, then <c>/confirm</c>).</summary>
    EnrolmentRequired = 2,
}

/// <summary>A short-lived token for the next sign-in step. It authorizes nothing else.</summary>
/// <param name="Token">Opaque token.</param>
/// <param name="ExpiresAt">Expiry (UTC, 5 minutes).</param>
public sealed record ChallengeDto(string Token, DateTimeOffset ExpiresAt);

/// <summary>The result of <c>POST /auth/login</c>.</summary>
/// <param name="Status">Which step comes next.</param>
/// <param name="Session">Set when <c>status</c> is <c>signedIn</c>.</param>
/// <param name="Challenge">Set when <c>status</c> is <c>twoFactorRequired</c> or <c>enrolmentRequired</c>.</param>
public sealed record LoginResponse(LoginStatus Status, SessionResponse? Session, ChallengeDto? Challenge);

/// <summary>Why a sign-in step failed. The API maps each to a status code and Problem Details type.</summary>
public enum AuthFailure
{
    /// <summary>401 <c>invalid-credentials</c>: unknown e-mail or wrong password (never says which).</summary>
    InvalidCredentials = 0,

    /// <summary>429 <c>locked-out</c> with <c>Retry-After</c>: 5 failures, locked for 15 minutes.</summary>
    LockedOut = 1,

    /// <summary>401 <c>invalid-code</c>: wrong or replayed TOTP code.</summary>
    InvalidCode = 2,

    /// <summary>401 <c>invalid-challenge</c>: the 2FA or enrolment token is invalid or expired; sign in again.</summary>
    InvalidChallenge = 3,

    /// <summary>400 <c>turnstile-failed</c>: the bot check failed.</summary>
    TurnstileFailed = 4,

    /// <summary>401 <c>session-expired</c>: no, invalid, reused or expired refresh token, or an admin session idle for 30 minutes.</summary>
    SessionExpired = 5,
}

/// <summary>The refresh cookie to set: the raw token and its expiry.</summary>
public sealed record RefreshCookie(string Token, DateTimeOffset ExpiresAt);

/// <summary>The outcome of a sign-in step: a value (and maybe a cookie), or a failure.</summary>
public sealed record AuthResult<T>(T? Value, RefreshCookie? Cookie, AuthFailure? Failure, DateTimeOffset? LockoutEnd = null)
    where T : class
{
    public bool Succeeded => Failure is null;

    public static AuthResult<T> Ok(T value, RefreshCookie? cookie = null) => new(value, cookie, null);

    public static AuthResult<T> Fail(AuthFailure failure, DateTimeOffset? lockoutEnd = null) => new(null, null, failure, lockoutEnd);
}

/// <summary>
/// Starts and continues sessions: one refresh-token family per sign-in, an access token per rotation. Admin sessions
/// get the short admin refresh lifetime and are tracked for idle expiry.
/// </summary>
public sealed class AuthSessionIssuer(
    IAccessTokenIssuer accessTokens,
    IRefreshTokenStore refreshTokens,
    ISessionActivity activity,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    /// <summary>The <c>amr</c> values for an account: admins and 2FA users only ever sign in with a TOTP code.</summary>
    public static IReadOnlyCollection<string> MethodsFor(UserAccount user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.TwoFactorEnabled
            ? [AuthMethods.Password, AuthMethods.OneTimePassword, AuthMethods.MultiFactor]
            : [AuthMethods.Password];
    }

    public async Task<AuthResult<SessionResponse>> StartAsync(UserAccount user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issued = await refreshTokens.StartFamilyAsync(user.Id, now + RefreshLifetime(user), cancellationToken);
        if (user.IsInRole(Roles.Admin))
        {
            // Signing in is activity. Rotations are not: a tab that refreshes on its own must not keep an idle admin session alive.
            activity.Touch(issued.FamilyId, now);
        }

        return Complete(user, issued);
    }

    /// <summary>Rotates <paramref name="current"/>; null when another request rotated it first.</summary>
    public async Task<AuthResult<SessionResponse>?> ContinueAsync(UserAccount user, RefreshTokenRecord current, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(current);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issued = await refreshTokens.RotateAsync(current, now + RefreshLifetime(user), cancellationToken);
        return issued is null ? null : Complete(user, issued);
    }

    private TimeSpan RefreshLifetime(UserAccount user) =>
        user.IsInRole(Roles.Admin) ? settings.AdminRefreshTokenLifetime : settings.RefreshTokenLifetime;

    private AuthResult<SessionResponse> Complete(UserAccount user, IssuedRefreshToken issued)
    {
        var isAdmin = user.IsInRole(Roles.Admin);

        var access = accessTokens.Issue(user, issued.FamilyId, MethodsFor(user));
        var session = new SessionResponse(
            access.Token,
            new DateTimeOffset(access.ExpiresAt, TimeSpan.Zero),
            isAdmin ? (int)settings.AdminIdleTimeout.TotalMinutes : null,
            CurrentUserDto.From(user));
        return AuthResult<SessionResponse>.Ok(session, new RefreshCookie(issued.Token, new DateTimeOffset(issued.ExpiresAt, TimeSpan.Zero)));
    }
}
