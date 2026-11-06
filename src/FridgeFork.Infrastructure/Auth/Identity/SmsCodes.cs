using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// One-time SMS codes, one per account and purpose, stored <b>hashed</b> in <c>AspNetUserTokens</c> (provider
/// <c>[AspNetUserStore]</c>, name <c>SmsCode.Enrolment</c> / <c>SmsCode.SignIn</c>). Every send makes a new random 6-digit
/// code that replaces the previous one of the same purpose, so two sends never carry the same code by construction. The
/// stored value is <c>v1|expiresUnixSeconds|attempts|salt|hash</c>, where the hash is an HMAC-SHA256 (keyed by a random
/// per-send salt) over the purpose, the phone number, the security stamp and the code: a changed number or security stamp
/// invalidates the code, and the clear code is never stored.
/// </summary>
internal static class SmsCodes
{
    public const string TokenProvider = RecoveryCodes.TokenProvider;
    private const string Version = "v1";

    public static string TokenName(SmsCodePurpose purpose) => purpose switch
    {
        SmsCodePurpose.Enrolment => "SmsCode.Enrolment",
        SmsCodePurpose.SignIn => "SmsCode.SignIn",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
    };

    /// <summary>A fresh random 6-digit code (leading zeros kept).</summary>
    public static string NewCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>The stored value for a newly sent <paramref name="code"/>, with no attempts used.</summary>
    public static string Protect(SmsCodePurpose purpose, string phone, string? securityStamp, string code, DateTimeOffset expiresAt)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return Format(new Entry(expiresAt.ToUnixTimeSeconds(), 0, salt, Hash(salt, purpose, phone, securityStamp, code)));
    }

    /// <summary>The parsed stored value, or null when missing or malformed.</summary>
    public static Entry? Parse(string? stored)
    {
        var parts = stored?.Split('|');
        if (parts is not { Length: 5 } || parts[0] != Version
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var attempts))
        {
            return null;
        }

        try
        {
            return new Entry(expires, attempts, Convert.FromBase64String(parts[3]), Convert.FromBase64String(parts[4]));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string Format(Entry entry) => string.Join(
        '|',
        Version,
        entry.ExpiresAtUnixSeconds.ToString(CultureInfo.InvariantCulture),
        entry.Attempts.ToString(CultureInfo.InvariantCulture),
        Convert.ToBase64String(entry.Salt),
        Convert.ToBase64String(entry.Hash));

    /// <summary>True when <paramref name="code"/> is the code behind <paramref name="entry"/> (constant-time).</summary>
    public static bool Matches(Entry entry, SmsCodePurpose purpose, string phone, string? securityStamp, string code) =>
        CryptographicOperations.FixedTimeEquals(entry.Hash, Hash(entry.Salt, purpose, phone, securityStamp, code));

    private static byte[] Hash(byte[] salt, SmsCodePurpose purpose, string phone, string? securityStamp, string code) =>
        HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(string.Join('\n', TokenName(purpose), phone, securityStamp ?? string.Empty, code)));

    /// <summary>A stored code.</summary>
    /// <param name="ExpiresAtUnixSeconds">When it stops working.</param>
    /// <param name="Attempts">Wrong guesses made against it so far.</param>
    /// <param name="Salt">The per-send HMAC key.</param>
    /// <param name="Hash">The HMAC of the code and what it is bound to.</param>
    internal sealed record Entry(long ExpiresAtUnixSeconds, int Attempts, byte[] Salt, byte[] Hash);
}
