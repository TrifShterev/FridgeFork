using System.Globalization;
using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.AspNetCore.DataProtection;

namespace FridgeFork.Infrastructure.Auth.Tokens;

/// <summary>
/// Sign-in step tokens (password → TOTP, password → enrolment), protected and time-limited by ASP.NET Core Data
/// Protection with one purpose string per <see cref="ChallengePurpose"/>, so a 2FA token can't be used to enrol.
/// Payload: user id, purpose and a random nonce. Lifetime: <see cref="AuthSettings.ChallengeLifetime"/>.
/// </summary>
public sealed class DataProtectionChallengeTokens(IDataProtectionProvider provider, AuthSettings settings, TimeProvider timeProvider) : IChallengeTokens
{
    private const string PurposeRoot = "FridgeFork.Auth.Challenge.v1";

    public IssuedChallenge Issue(Guid userId, ChallengePurpose purpose)
    {
        var expires = timeProvider.GetUtcNow() + settings.ChallengeLifetime;
        var payload = string.Join(
            '|',
            userId.ToString("N"),
            ((int)purpose).ToString(CultureInfo.InvariantCulture),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
        var token = Protector(purpose).Protect(payload, expires);
        return new IssuedChallenge(token, expires.UtcDateTime);
    }

    public Guid? Validate(string token, ChallengePurpose purpose)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        try
        {
            var payload = Protector(purpose).Unprotect(token, out _);
            var parts = payload.Split('|');
            return parts.Length == 3
                && parts[1] == ((int)purpose).ToString(CultureInfo.InvariantCulture)
                && Guid.TryParseExact(parts[0], "N", out var userId)
                ? userId
                : null;
        }
        catch (CryptographicException)
        {
            // Tampered, expired, for another purpose, or not a token at all.
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector(ChallengePurpose purpose) =>
        provider.CreateProtector(PurposeRoot, purpose.ToString()).ToTimeLimitedDataProtector();
}
