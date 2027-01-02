using FridgeFork.Application.Abstractions.Billing;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>A VAT number change made at the payment provider (<see cref="OrganizationVatNumbers.ChangeAsync"/>).</summary>
/// <param name="CustomerId">The provider customer.</param>
/// <param name="Before">The number it had before, or null.</param>
public sealed record VatNumberChange(string CustomerId, CustomerVatNumber? Before);

/// <summary>
/// Keeps an organization's VAT number (<c>Organizations.VatNumber</c>) on its customer at the payment provider, where it
/// decides the VAT of every Business invoice. FridgeFork's number wins over one the company typed on the provider's page;
/// without a number in FridgeFork the typed one stays (<see cref="IPaymentGateway.SetCustomerVatNumberAsync"/>). Logs never
/// carry a number.
/// </summary>
public sealed partial class OrganizationVatNumbers(
    IPaymentGateway gateway,
    IBillingStore store,
    BillingOptions options,
    ILogger<OrganizationVatNumbers> logger)
{
    /// <summary>
    /// The number changed (or was removed) in the admin: updates the organization's customer at the provider <b>before</b> the
    /// organization is saved. Returns null without a change at the provider: it is not configured, or the organization has no
    /// customer there (the first checkout link brings the number along). While checkout is off only a customer with a
    /// Business subscription is updated, because its invoices go on.
    /// </summary>
    /// <exception cref="PaymentVatNumberRejectedException">The provider refuses the number; nothing changed there.</exception>
    /// <exception cref="PaymentProviderException">The provider failed (502); save again.</exception>
    public async Task<VatNumberChange?> ChangeAsync(Guid organizationId, string? vatNumber, CancellationToken cancellationToken)
    {
        if (!options.ProviderConfigured)
        {
            return null;
        }

        var history = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        var known = BusinessReads.CustomerIdOf(history, gateway.Provider);
        if (known is null && !options.CheckoutEnabled)
        {
            return null;
        }

        if (await gateway.FindOrganizationCustomerAsync(organizationId, known, cancellationToken) is not { } customerId)
        {
            return null;
        }

        var before = await gateway.SetCustomerVatNumberAsync(customerId, Wanted(vatNumber), cancellationToken);
        return new VatNumberChange(customerId, before);
    }

    /// <summary>
    /// The organization was not saved after <see cref="ChangeAsync"/>: puts the earlier number back at the provider. Never
    /// throws: a failure is logged, and the next save of the number or the next checkout link corrects it.
    /// </summary>
    public async Task UndoAsync(Guid organizationId, VatNumberChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            _ = await gateway.SetCustomerVatNumberAsync(change.CustomerId, change.Before, CancellationToken.None);
        }
        catch (Exception ex)
        {
            LogUndoFailed(logger, ex, organizationId);
        }
    }

    /// <summary>
    /// A checkout is about to open for <paramref name="customerId"/>: the provider gets the organization's number, or loses one
    /// FridgeFork set earlier. A number the provider refuses is logged and the checkout opens without it (its page then asks
    /// for one).
    /// </summary>
    public async Task ApplyAtCheckoutAsync(Guid organizationId, string customerId, string? vatNumber, CancellationToken cancellationToken)
    {
        try
        {
            _ = await gateway.SetCustomerVatNumberAsync(customerId, Wanted(vatNumber), cancellationToken);
        }
        catch (PaymentVatNumberRejectedException)
        {
            LogRefusedAtCheckout(logger, organizationId);
        }
    }

    private static CustomerVatNumber? Wanted(string? vatNumber) => vatNumber is null ? null : new CustomerVatNumber(vatNumber);

    [LoggerMessage(Level = LogLevel.Error, Message =
        "The organization {OrganizationId} was not saved, and its old VAT number could not be put back at the payment provider. Save the organization again")]
    private static partial void LogUndoFailed(ILogger logger, Exception exception, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "The payment provider refuses the VAT number of organization {OrganizationId}; the checkout opened without it, so VAT may be added")]
    private static partial void LogRefusedAtCheckout(ILogger logger, Guid organizationId);
}
