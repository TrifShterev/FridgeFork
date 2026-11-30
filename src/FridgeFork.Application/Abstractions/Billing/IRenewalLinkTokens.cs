namespace FridgeFork.Application.Abstractions.Billing;

/// <summary>
/// Signed, time-limited tokens for the prepaid renewal link in reminder e-mails (<c>GET /api/v1/billing/renew?token=…</c>).
/// Checkout URLs expire after an hour, so the e-mail links to FridgeFork, which creates a fresh session. Implemented in
/// <c>Infrastructure/Payments</c> with ASP.NET Core Data Protection; registered singleton by <c>AddPayments()</c>.
/// </summary>
public interface IRenewalLinkTokens
{
    /// <summary>A URL-safe token for the subscription's owner, valid until <paramref name="expiresAtUtc"/>.</summary>
    string Issue(Guid userId, Guid subscriptionId, DateTime expiresAtUtc);

    /// <summary>The claims of a valid token, or null when it is tampered, expired or not a token.</summary>
    RenewalLinkClaims? Validate(string? token);
}

/// <summary>What a renewal link names.</summary>
/// <param name="UserId">The account the reminder was sent to.</param>
/// <param name="SubscriptionId">The prepaid subscription being renewed.</param>
public sealed record RenewalLinkClaims(Guid UserId, Guid SubscriptionId);
