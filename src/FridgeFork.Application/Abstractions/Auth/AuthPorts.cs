namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// Issues 15-minute JWT access tokens (HS256). Implemented in <c>Infrastructure/Auth</c>, singleton.
/// Claims: <c>sub</c> (user id), <c>sid</c> (session = refresh-token family), <c>role</c> (each role),
/// <c>amr</c> (<c>pwd</c>, plus <c>otp</c> and <c>mfa</c> after a TOTP step), <c>jti</c>. No e-mail or name (no PII).
/// </summary>
public interface IAccessTokenIssuer
{
    AccessToken Issue(UserAccount user, Guid sessionId, IReadOnlyCollection<string> authMethods);
}

/// <summary>An access token and its expiry (UTC).</summary>
public sealed record AccessToken(string Token, DateTime ExpiresAt);

/// <summary>Values of the <c>amr</c> claim (RFC 8176).</summary>
public static class AuthMethods
{
    public const string Password = "pwd";
    public const string OneTimePassword = "otp";
    public const string MultiFactor = "mfa";
}

/// <summary>
/// Short-lived, purpose-bound, tamper-proof tokens that carry a user id between the steps of a sign-in
/// (password → TOTP code, or password → authenticator enrolment). Not bearer tokens: they authorize nothing but the
/// next step. Implemented with ASP.NET Core Data Protection in <c>Infrastructure/Auth</c>, singleton.
/// </summary>
public interface IChallengeTokens
{
    IssuedChallenge Issue(Guid userId, ChallengePurpose purpose);

    /// <summary>Returns the user id, or null when the token is invalid, expired or for another purpose.</summary>
    Guid? Validate(string token, ChallengePurpose purpose);
}

/// <summary>What a challenge token lets the holder do next.</summary>
public enum ChallengePurpose
{
    /// <summary>Send a TOTP code (<c>POST /auth/login/2fa</c>).</summary>
    TwoFactor = 0,

    /// <summary>Enrol an authenticator (<c>POST /auth/2fa/enrol/start</c> and <c>/confirm</c>). Admins without 2FA only.</summary>
    Enrolment = 1,
}

/// <summary>A challenge token and its expiry (UTC).</summary>
public sealed record IssuedChallenge(string Token, DateTime ExpiresAt);

/// <summary>
/// Verifies a Cloudflare Turnstile token. Implemented in <c>Infrastructure/Auth</c>: the Cloudflare siteverify client,
/// or an always-pass fake (the default in Development and Testing; <c>Turnstile:Provider</c>).
/// </summary>
public interface ITurnstileVerifier
{
    Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken);
}

/// <summary>
/// Last activity per session (<c>sid</c>), for the 30-minute admin idle expiry, and the sessions that were signed
/// out (their access tokens stop working at once). In memory, singleton: the deployment runs one replica. After a
/// restart the refresh token's own timestamps are the fallback (stricter, never looser).
/// </summary>
public interface ISessionActivity
{
    void Touch(Guid sessionId, DateTime nowUtc);

    DateTime? LastActivity(Guid sessionId);

    void End(Guid sessionId, DateTime nowUtc);

    bool IsEnded(Guid sessionId);
}

/// <summary>
/// The caller of the current request, from the validated access token (never from the body or URL).
/// Implemented over <c>HttpContext</c> in <c>Infrastructure/Auth</c>, scoped.
/// </summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    /// <summary>The <c>sub</c> claim, or null for guests.</summary>
    Guid? UserId { get; }

    /// <summary>The <c>sid</c> claim (refresh-token family), or null.</summary>
    Guid? SessionId { get; }

    bool IsInRole(string role);

    /// <summary>True when the access token carries <c>amr=mfa</c> (signed in with a TOTP code).</summary>
    bool HasMultiFactor { get; }

    /// <summary>True when the request carries the deploy pipeline's valid ops key (<c>X-Ops-Key</c>).</summary>
    bool HasOpsKey { get; }

    /// <summary>The caller's IP address, or null.</summary>
    string? IpAddress { get; }
}

/// <summary>
/// Token lifetimes. Bound from <c>Auth:*</c> by <c>AddAuth()</c>; the defaults are the product rules.
/// </summary>
public sealed record AuthSettings
{
    /// <summary>Access token (JWT) lifetime: 15 minutes.</summary>
    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Refresh token lifetime for users: 14 days (renewed on each rotation).</summary>
    public TimeSpan RefreshTokenLifetime { get; init; } = TimeSpan.FromDays(14);

    /// <summary>
    /// How long a refresh token that was just replaced still works, for a browser that never stored the new cookie (a page
    /// load interrupted the refresh): 30 seconds from its first replacement, never extended. Only while no successor was
    /// used, and never for admins. Zero or negative turns it off: every second use of a token then ends the session.
    /// </summary>
    public TimeSpan RefreshReuseGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Admin sessions end after this long without a request: 30 minutes.</summary>
    public TimeSpan AdminIdleTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Lifetime of the 2FA and enrolment challenge tokens: 5 minutes.</summary>
    public TimeSpan ChallengeLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Failed passwords or codes in a <see cref="FailureWindow"/> that cost no wait: 5. Failure number 5 (and every one
    /// after it) locks the account for the delay of <c>LoginThrottlePolicy.DelayAfter</c>.
    /// </summary>
    public int FreeFailedAttempts { get; init; } = 5;

    /// <summary>Failures per throttle step: 5. The delay doubles after each step (5–9: 30 s, 10–14: 1 min, 15–19: 2 min, ...).</summary>
    public int FailuresPerStep { get; init; } = 5;

    /// <summary>The delay of the first throttle step (failures 5–9 by default): 30 seconds.</summary>
    public TimeSpan FirstThrottleDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long failures are counted together: 24 hours from the <b>first</b> failure. The next failure after that starts
    /// a new window at count 1, even while failures continue. A complete sign-in or a password reset also resets the count.
    /// </summary>
    public TimeSpan FailureWindow { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// The longest a failed-login lockout lasts: 24 hours (the cap of the doubling delay). A <c>LockoutEnd</c> further away
    /// than this from now is a deliberate disable, not a throttle: it ends sessions and blocks password resets.
    /// </summary>
    public TimeSpan MaxLockoutDuration { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Accounts without a password (an external provider only) prove who they are for a security change (turning on 2FA, connecting a provider, ...)
    /// with a fresh sign-in: the session must have started within this window. 10 minutes.
    /// </summary>
    public TimeSpan ReauthenticationWindow { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Refresh token lifetime for admins: one access-token lifetime plus the idle timeout (45 minutes). The exact idle
    /// check uses <see cref="ISessionActivity"/>; this is the database backstop.
    /// </summary>
    public TimeSpan AdminRefreshTokenLifetime => AccessTokenLifetime + AdminIdleTimeout;
}
