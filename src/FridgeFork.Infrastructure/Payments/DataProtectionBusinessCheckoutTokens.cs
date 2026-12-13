using System.Globalization;
using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>
/// Business checkout-link tokens protected and time-limited by ASP.NET Core Data Protection (purpose
/// <c>FridgeFork.Billing.BusinessCheckout.v1</c>, distinct from the renewal link). Payload: organization id, company admin
/// id, kitchens, period, a random nonce. Base64url, so the token goes into a query string as is.
/// </summary>
public sealed class DataProtectionBusinessCheckoutTokens(IDataProtectionProvider provider) : IBusinessCheckoutTokens
{
    private const string Purpose = "FridgeFork.Billing.BusinessCheckout.v1";

    public string Issue(BusinessCheckoutClaims claims, DateTime expiresAtUtc)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var payload = string.Join(
            '|',
            claims.OrganizationId.ToString("N"),
            claims.CompanyAdminId.ToString("N"),
            claims.Kitchens.ToString(CultureInfo.InvariantCulture),
            claims.Period.ToString(),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)));
        var bytes = Protector().Protect(
            System.Text.Encoding.UTF8.GetBytes(payload),
            new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)));
        return WebEncoders.Base64UrlEncode(bytes);
    }

    public BusinessCheckoutClaims? Validate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024)
        {
            return null;
        }

        try
        {
            var bytes = Protector().Unprotect(WebEncoders.Base64UrlDecode(token), out _);
            var parts = System.Text.Encoding.UTF8.GetString(bytes).Split('|');
            return parts.Length == 5
                && Guid.TryParseExact(parts[0], "N", out var organizationId)
                && Guid.TryParseExact(parts[1], "N", out var companyAdminId)
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var kitchens)
                && Enum.TryParse<BillingPeriod>(parts[3], ignoreCase: false, out var period)
                && Enum.IsDefined(period)
                ? new BusinessCheckoutClaims(organizationId, companyAdminId, kitchens, period)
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
