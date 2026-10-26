using System.Security.Cryptography;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// RFC 6238 time-based one-time passwords (HMAC-SHA1, 6 digits, 30 s) from a Base32 authenticator key, to play the
/// authenticator app. Identity accepts codes of the current step and two steps either side, so tests use offsets
/// -1, 0 and +1 to get up to three different valid codes (a code works once).
/// </summary>
public static class Totp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Code(string sharedKey, int stepOffset = 0) => CodeAt(sharedKey, DateTimeOffset.UtcNow, stepOffset);

    /// <summary>The code for the 30-second step that contains <paramref name="at"/> (plus <paramref name="stepOffset"/> steps).</summary>
    public static string CodeAt(string sharedKey, DateTimeOffset at, int stepOffset = 0)
    {
        var key = DecodeBase32(sharedKey);
        var step = (at.ToUnixTimeSeconds() / 30) + stepOffset;

        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>A six-digit code that is not valid now (none of the five accepted steps).</summary>
    public static string WrongCode(string sharedKey)
    {
        var valid = Enumerable.Range(-2, 5).Select(offset => Code(sharedKey, offset)).ToHashSet(StringComparer.Ordinal);
        for (var candidate = 0; ; candidate++)
        {
            var text = candidate.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
            if (!valid.Contains(text))
            {
                return text;
            }
        }
    }

    private static byte[] DecodeBase32(string text)
    {
        var clean = new string([.. text.Where(c => !char.IsWhiteSpace(c) && c != '=')]).ToUpperInvariant();
        var bytes = new List<byte>(clean.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;
        foreach (var c in clean)
        {
            var value = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException($"'{c}' is not a Base32 character.");
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)((buffer >> bits) & 0xFF));
            }
        }

        return [.. bytes];
    }
}
