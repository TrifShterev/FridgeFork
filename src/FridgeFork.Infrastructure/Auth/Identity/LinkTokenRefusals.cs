using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// Says why a token from an e-mailed link (confirmation, password reset) was refused. The user always gets the same "invalid
/// link" answer; only the log tells an expired link from a lost key or a changed account. The reasons never contain the token
/// or an e-mail address.
/// </summary>
internal static partial class LinkTokenRefusals
{
    public const string Expired = "expired";
    public const string AnotherUser = "issued for another user";
    public const string AnotherPurpose = "issued for another purpose";
    public const string AccountChanged = "account state changed since it was sent";
    public const string UnknownUser = "unknown user";
    public const string Malformed = "malformed token";
    public const string SaveLost = "the token is valid, but the save lost to parallel changes";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>A token that cannot be decrypted or read: damaged, made with a key that is gone, or the key ring does not answer.</summary>
    public static string Unreadable(Exception exception) => $"unreadable token or key problem ({exception.GetType().Name})";

    /// <summary>
    /// Why ASP.NET Core Identity's <c>DataProtectorTokenProvider</c> refuses <paramref name="token"/>, or null when nothing is
    /// wrong with it. It reads the same fields as that provider does (creation time, user id, purpose, security stamp), which
    /// answers only yes or no.
    /// </summary>
    /// <param name="protector">The provider's protector (purpose = its options' name).</param>
    /// <param name="token">Identity's base64 token.</param>
    /// <param name="userId">The user named by the link.</param>
    /// <param name="purpose">The token purpose.</param>
    /// <param name="securityStamp">The account's present security stamp.</param>
    /// <param name="lifetime">The provider's token lifespan.</param>
    public static string? OfIdentityToken(IDataProtector protector, string token, string userId, string purpose, string? securityStamp, TimeSpan lifetime)
    {
        try
        {
            using var reader = Reader(protector.Unprotect(Convert.FromBase64String(token)));
            if (new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero) + lifetime < DateTimeOffset.UtcNow) // Identity reads the real clock
            {
                return Expired;
            }

            if (!string.Equals(reader.ReadString(), userId, StringComparison.Ordinal))
            {
                return AnotherUser;
            }

            if (!string.Equals(reader.ReadString(), purpose, StringComparison.Ordinal))
            {
                return AnotherPurpose;
            }

            return CryptographicOperations.FixedTimeEquals(Utf8.GetBytes(reader.ReadString()), Utf8.GetBytes(securityStamp ?? string.Empty))
                ? null
                : AccountChanged;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Unreadable(ex);
        }
    }

    public static BinaryReader Reader(byte[] payload) => new(new MemoryStream(payload), Utf8);

    public static BinaryWriter Writer(Stream stream) => new(stream, Utf8, leaveOpen: true);

    [LoggerMessage(Level = LogLevel.Information, Message = "E-mail confirmation link refused for user {UserId}: {Reason}")]
    public static partial void LogConfirmationRefused(ILogger logger, Guid userId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password reset link refused for user {UserId}: {Reason}")]
    public static partial void LogResetRefused(ILogger logger, Guid userId, string reason);
}
