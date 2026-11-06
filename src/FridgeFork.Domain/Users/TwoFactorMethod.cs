namespace FridgeFork.Domain.Users;

/// <summary>How a user receives their second sign-in factor. Admins and SuperAdmins use Authenticator only.</summary>
public enum TwoFactorMethod
{
    /// <summary>A TOTP authenticator app.</summary>
    Authenticator = 0,

    /// <summary>A one-time code sent by SMS (User and Pro roles only).</summary>
    Sms = 1,
}
