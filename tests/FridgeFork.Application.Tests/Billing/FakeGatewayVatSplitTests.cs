using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// The fake gateway mirrors Stripe's tax-inclusive prices: the listed gross is what is charged, the VAT is split out of it
/// (net = gross - VAT), never added on top.
/// </summary>
public sealed class FakeGatewayVatSplitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static FakePaymentGateway Gateway() => new(new BillingOptions(), new PlansOptions(), TimeProvider.System);

    [Theory]
    [InlineData(PriceRegion.Bulgaria, "BG", BillingTier.Pro, BillingPeriod.Monthly, 2.99, 2.49, 0.50)]
    [InlineData(PriceRegion.Europe, "FI", BillingTier.Pro, BillingPeriod.Monthly, 4.99, 3.98, 1.01)]
    [InlineData(PriceRegion.Europe, "DE", BillingTier.Pro, BillingPeriod.Monthly, 4.99, 4.19, 0.80)]
    public async Task TheGrossListPrice_IsSplitIntoNetAndVat(PriceRegion region, string country, BillingTier tier, BillingPeriod period, double gross, double net, double vat)
    {
        var quote = await Gateway().QuoteAsync(new QuoteRequest(tier, period, PaymentMethodGroup.AutoRenew, country, region), Token);

        quote.AmountGross.ShouldBe((decimal)gross);
        quote.AmountNet.ShouldBe((decimal)net);
        quote.Vat.ShouldBe((decimal)vat);
        (quote.AmountNet + quote.Vat).ShouldBe(quote.AmountGross);
    }

    [Theory]
    [InlineData(BillingTier.Pro, BillingPeriod.Yearly, 49.99)]
    [InlineData(BillingTier.Premium, BillingPeriod.Monthly, 8.99)]
    [InlineData(BillingTier.Premium, BillingPeriod.Yearly, 89.99)]
    [InlineData(BillingTier.Business, BillingPeriod.Monthly, 99.99)]
    [InlineData(BillingTier.Business, BillingPeriod.Yearly, 999)]
    public async Task TheGrossIsAlwaysTheListPrice_WhateverTheCountry(BillingTier tier, BillingPeriod period, double listed)
    {
        foreach (var country in new[] { "FI", "DE", "SE" })
        {
            var quote = await Gateway().QuoteAsync(new QuoteRequest(tier, period, PaymentMethodGroup.AutoRenew, country), Token);

            quote.AmountGross.ShouldBe((decimal)listed, country);
        }
    }
}
