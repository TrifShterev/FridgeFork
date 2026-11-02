namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// Password-reset tokens over ASP.NET Core Identity (the Data Protection token provider, 1-hour lifetime; see
/// <c>AddAuth()</c>). A token is bound to the account's security stamp, so it works once: the reset changes the stamp.
/// Implemented by application-api in <c>Infrastructure/Auth/Identity</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// Never logs tokens or passwords.
/// </summary>
public interface IPasswordResets
{
    /// <summary>
    /// Creates a reset token for the account, already URL-safe (base64url, no padding), or null when the account does
    /// not exist.
    /// </summary>
    Task<string?> CreateTokenAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Checks <paramref name="token"/> (as returned by <see cref="CreateTokenAsync"/>) and sets
    /// <paramref name="newPassword"/> (Identity's password validators apply). On success it also updates the security
    /// stamp and clears any lockout (lockout end and failed-attempt count). Two-factor settings stay as they are. Never
    /// throws for a bad token or a rejected password: see <see cref="PasswordResetResult"/>.
    /// </summary>
    Task<PasswordResetResult> ResetAsync(Guid userId, string token, string newPassword, CancellationToken cancellationToken);
}

/// <summary>The outcome of a password reset.</summary>
public enum PasswordResetStatus
{
    Succeeded = 0,

    /// <summary>Unknown account, malformed, expired or already used token.</summary>
    InvalidToken = 1,

    /// <summary>The token was valid but the password policy rejected the password (<see cref="PasswordResetResult.ErrorCodes"/>).</summary>
    InvalidPassword = 2,
}

/// <summary>The outcome of <see cref="IPasswordResets.ResetAsync"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="ErrorCodes">Identity error codes of a rejected password (e.g. <c>PasswordTooShort</c>), never the password.</param>
public sealed record PasswordResetResult(PasswordResetStatus Status, IReadOnlyList<string> ErrorCodes)
{
    public static PasswordResetResult Succeeded { get; } = new(PasswordResetStatus.Succeeded, []);

    public static PasswordResetResult InvalidToken { get; } = new(PasswordResetStatus.InvalidToken, []);

    public static PasswordResetResult InvalidPassword(IReadOnlyList<string> errorCodes) => new(PasswordResetStatus.InvalidPassword, errorCodes);
}
