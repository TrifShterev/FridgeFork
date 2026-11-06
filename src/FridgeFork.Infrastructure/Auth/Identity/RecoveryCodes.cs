using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Users.Auth;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// 2FA recovery codes, stored <b>hashed</b>. A code is 10 random characters from a 26-symbol alphabet (about 47 bits),
/// shown once as <c>XXXXX-XXXXX</c>. Only the lower-case hex SHA-256 of the normalised code is kept, <c>;</c>-joined, in
/// the place Identity keeps recovery codes (<c>AspNetUserTokens</c>, provider <c>[AspNetUserStore]</c>, name
/// <c>RecoveryCodes</c>), so Identity's <c>CountRecoveryCodesAsync</c> still counts them. A fast hash is enough for random
/// high-entropy codes. Comparison is constant-time over every stored entry. Entries written before hashing (clear-text
/// codes, dev/E2E accounts only) never match a hash, so they simply stop working.
/// </summary>
internal static class RecoveryCodes
{
    public const string TokenProvider = "[AspNetUserStore]";
    public const string TokenName = "RecoveryCodes";

    /// <summary>Identity's alphabet: no vowels (no words), no look-alikes (0/O, 1/I/L).</summary>
    private const string Alphabet = "23456789BCDFGHJKMNPQRTVWXY";

    public static IReadOnlyList<string> Create(int count)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        Span<char> chars = stackalloc char[11];
        while (codes.Count < count)
        {
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = i == 5 ? '-' : Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }

            codes.Add(new string(chars));
        }

        return [.. codes];
    }

    /// <summary>Lower-case hex SHA-256 of the normalised code (upper case, <c>XXXXX-XXXXX</c>).</summary>
    public static string Hash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(TwoFactorCodes.NormalizeRecoveryCode(code))));

    /// <summary>
    /// The stored value without the entry that matches <paramref name="code"/>, or null when none matches. Every entry is
    /// compared (no early exit), each in constant time.
    /// </summary>
    public static string? Redeem(string? stored, string? code)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var presented = Encoding.ASCII.GetBytes(Hash(code));
        var entries = stored.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var match = -1;
        for (var i = 0; i < entries.Length; i++)
        {
            var candidate = Encoding.ASCII.GetBytes(entries[i]);
            if (CryptographicOperations.FixedTimeEquals(candidate, presented) && match < 0)
            {
                match = i;
            }
        }

        return match < 0 ? null : string.Join(';', entries.Where((_, i) => i != match));
    }
}
