using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Abstractions.Billing;

/// <summary>
/// Signed, time-limited, single-purpose tokens for the Business checkout link a SuperAdmin sends to an organization's
/// company admin (<c>GET /api/v1/billing/business-checkout?token=…</c>). Built like <see cref="IRenewalLinkTokens"/> (ASP.NET
/// Core Data Protection, its own purpose string, so a renewal token is never a Business token and the other way round).
/// Implemented in <c>Infrastructure/Payments</c>; registered singleton by <c>AddPayments()</c>.
/// </summary>
public interface IBusinessCheckoutTokens
{
    /// <summary>A URL-safe token naming the offer, valid until <paramref name="expiresAtUtc"/>.</summary>
    string Issue(BusinessCheckoutClaims claims, DateTime expiresAtUtc);

    /// <summary>The claims of a valid token, or null when it is tampered, expired, for another purpose or not a token.</summary>
    BusinessCheckoutClaims? Validate(string? token);
}

/// <summary>What a Business checkout link names. The price itself is never in the token: it is read at click time.</summary>
/// <param name="OrganizationId">The organization that will own the subscription.</param>
/// <param name="CompanyAdminId">The company admin the link was sent to (the subscription's <c>UserId</c>).</param>
/// <param name="Kitchens">Paid kitchens (the Stripe quantity), 1–500.</param>
/// <param name="Period">Monthly or yearly.</param>
public sealed record BusinessCheckoutClaims(Guid OrganizationId, Guid CompanyAdminId, int Kitchens, BillingPeriod Period);
