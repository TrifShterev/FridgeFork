using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Billing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>
/// Renewal-link tokens protected and time-limited by ASP.NET Core Data Protection (purpose
/// <c>FridgeFork.Billing.RenewalLink.v1</c>). Payload: user id, subscription id, a random nonce. Base64url, so the token
/// goes into a query string as is.
/// </summary>
public sealed class DataProtectionRenewalLinkTokens(IDataProtectionProvider provider) : IRenewalLinkTokens
{
    private const string Purpose = "FridgeFork.Billing.RenewalLink.v1";

    public string Issue(Guid userId, Guid subscriptionId, DateTime expiresAtUtc)
    {
        var payload = string.Join(
            '|',
            userId.ToString("N"),
            subscriptionId.ToString("N"),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)));
        var bytes = Protector().Protect(
            System.Text.Encoding.UTF8.GetBytes(payload),
            new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)));
        return WebEncoders.Base64UrlEncode(bytes);
    }

    public RenewalLinkClaims? Validate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024)
        {
            return null;
        }

        try
        {
            var bytes = Protector().Unprotect(WebEncoders.Base64UrlDecode(token), out _);
            var parts = System.Text.Encoding.UTF8.GetString(bytes).Split('|');
            return parts.Length == 3
                && Guid.TryParseExact(parts[0], "N", out var userId)
                && Guid.TryParseExact(parts[1], "N", out var subscriptionId)
                ? new RenewalLinkClaims(userId, subscriptionId)
                : null;
        }
        catch (CryptographicException)
        {
            return null; // tampered, expired or for another purpose
        }
        catch (FormatException)
        {
            return null; // not base64url
        }
    }

    private ITimeLimitedDataProtector Protector() =>
        provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}
