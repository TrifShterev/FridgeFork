namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// The account store as the auth use cases need it (a façade over ASP.NET Core Identity's <c>UserManager</c>).
/// Implemented by application-api in <c>Infrastructure/Auth</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// <para>
/// Failure counting and lockout live here: <see cref="CheckPasswordAsync"/> and
/// <see cref="CheckAuthenticatorCodeAsync"/> count every failure in a window that opens at the first failure and lasts
/// <see cref="AuthSettings.FailureWindow"/> (24 h), and lock the account progressively
/// (<c>Users/Auth/LoginThrottlePolicy</c>: the 5th failure and each one after it lock for 30 s, doubling every 5 failures
/// up to 24 h). Checks made while locked out are not counted. A success does <b>not</b> reset the counter: the handler calls
/// <see cref="ResetFailedAttemptsAsync"/> once the whole sign-in (password and, when required, the code) succeeded.
/// </para>
/// </summary>
public interface IUserAccounts
{
    /// <summary>Finds an account by e-mail (normalized, case-insensitive), or null.</summary>
    Task<UserAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>Finds an account by id, or null.</summary>
    Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Checks the password and counts a failure (possibly locking the account).</summary>
    Task<CredentialCheck> CheckPasswordAsync(Guid userId, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Hashes <paramref name="password"/> against a dummy hash, so a sign-in for an unknown e-mail costs as much
    /// time as one for a known e-mail (no account enumeration by timing).
    /// </summary>
    void SimulatePasswordCheck(string password);

    /// <summary>
    /// Checks a 6-digit TOTP code (RFC 6238, SHA-1, 30 s) against the account's authenticator key, whether or not
    /// 2FA is enabled yet (enrolment confirms with this too). A code already accepted for the account in the last
    /// 2 minutes is rejected (no replay). Counts a failure like a wrong password.
    /// </summary>
    Task<CredentialCheck> CheckAuthenticatorCodeAsync(Guid userId, string code, CancellationToken cancellationToken);

    /// <summary>Clears the failure counter and closes its window after a complete sign-in.</summary>
    Task ResetFailedAttemptsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the account's authenticator key for enrolment, creating one when it has none. While 2FA is not yet
    /// enabled, calling it again returns the same key (the QR code survives a page reload).
    /// </summary>
    Task<AuthenticatorSetup> GetOrCreateAuthenticatorKeyAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Turns on 2FA after the first valid code.</summary>
    Task EnableTwoFactorAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>An account. Never carries the password hash or the authenticator key.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail (also the user name).</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Roles">
/// The account's <b>effective</b> Identity role names ("User", "Pro", "Admin", "SuperAdmin"): the stored roles, minus
/// <c>Pro</c> once <paramref name="ProExpiresAt"/> has passed. These go into the access token.
/// </param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled and required at sign-in.</param>
/// <param name="HasAuthenticatorKey">An authenticator key exists (possibly not confirmed yet).</param>
/// <param name="LockoutEnd">When the current lockout ends (UTC), or null when not locked out.</param>
/// <param name="ProExpiresAt">When Pro access ends (UTC), or null (no expiry, or not a Pro account).</param>
/// <param name="PreferredLanguage">The remembered UI language (e-mails fall back to it), or null.</param>
/// <param name="CommentEmails">The user wants comment e-mails (replies, comments on their recipes). On by default.</param>
public sealed record UserAccount(
    Guid Id,
    string Email,
    string? DisplayName,
    IReadOnlyList<string> Roles,
    bool TwoFactorEnabled,
    bool HasAuthenticatorKey,
    DateTimeOffset? LockoutEnd,
    DateTimeOffset? ProExpiresAt = null,
    Domain.Common.Language? PreferredLanguage = null,
    bool CommentEmails = true)
{
    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.Ordinal);

    /// <summary>The highest level of the effective roles.</summary>
    public Domain.Common.RoleLevel Level => Domain.Common.Roles.LevelOf(Roles);
}

/// <summary>The outcome of a password or code check.</summary>
public enum CredentialCheckStatus
{
    Succeeded = 0,
    Failed = 1,

    /// <summary>The account is locked out (before or because of this attempt).</summary>
    LockedOut = 2,
}

/// <summary>A password or code check.</summary>
/// <param name="Status">The outcome.</param>
/// <param name="LockedOutNow">True when this very failure locked the account (audit "auth.lockout").</param>
/// <param name="LockoutEnd">When the lockout ends (UTC), when locked out.</param>
public sealed record CredentialCheck(CredentialCheckStatus Status, bool LockedOutNow = false, DateTimeOffset? LockoutEnd = null)
{
    public static CredentialCheck Success { get; } = new(CredentialCheckStatus.Succeeded);
}

/// <summary>What an authenticator app needs.</summary>
/// <param name="SharedKey">The Base32 key, grouped in blocks of 4 for manual entry.</param>
/// <param name="AuthenticatorUri">The <c>otpauth://totp/...</c> URI for the QR code.</param>
public sealed record AuthenticatorSetup(string SharedKey, string AuthenticatorUri);
