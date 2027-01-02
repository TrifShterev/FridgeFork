using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Billing;

/// <summary>
/// The one place that builds the signed pay link of a prepaid contract (<c>GET /api/v1/billing/renew?token=…</c>, answered by
/// <see cref="RenewPrepaidHandler"/>): in the contract confirmation of a free trial, in the trial reminders and in the renewal
/// reminders. The link only opens a payment page; nothing is charged without the customer's action there.
/// </summary>
public sealed class PrepaidPayLinks(IRenewalLinkTokens tokens, AppOptions app)
{
    /// <summary>
    /// The link for <paramref name="subscription"/>, valid until <paramref name="validUntilUtc"/>, at the API's address
    /// (<see cref="AppOptions.NormalizedApiBaseUrl"/>); null when no address is configured.
    /// </summary>
    public string? Create(Subscription subscription, DateTime validUntilUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return app.NormalizedApiBaseUrl() is { } apiBaseUrl
            ? $"{apiBaseUrl}{SendPrepaidRenewalRemindersHandler.RenewPath}?token={Uri.EscapeDataString(tokens.Issue(subscription.UserId, subscription.Id, validUntilUtc))}"
            : null;
    }
}
