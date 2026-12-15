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
    public async Task TheGrossIsAlwaysTheListPrice_WhateverTheCountry(BillingTier tier, BillingPeriod period, double listed)
    {
        foreach (var country in new[] { "FI", "DE", "SE" })
        {
            var quote = await Gateway().QuoteAsync(new QuoteRequest(tier, period, PaymentMethodGroup.AutoRenew, country), Token);

            quote.AmountGross.ShouldBe((decimal)listed, country);
        }
    }

    // Business is listed EXCLUDING VAT: the list price is the net, VAT is added on top (half away from zero).
    [Theory]
    [InlineData("FI", BillingPeriod.Yearly, 999, 254.75, 1253.75)]
    [InlineData("DE", BillingPeriod.Yearly, 999, 189.81, 1188.81)]
    [InlineData("SE", BillingPeriod.Yearly, 999, 249.75, 1248.75)]
    [InlineData("FI", BillingPeriod.Monthly, 99.99, 25.50, 125.49)]
    [InlineData("DE", BillingPeriod.Monthly, 99.99, 19.00, 118.99)]
    public async Task TheBusinessListPrice_IsTheNet_AndTheVatIsAddedOnTop(string country, BillingPeriod period, double listed, double vat, double gross)
    {
        var quote = await Gateway().QuoteAsync(new QuoteRequest(BillingTier.Business, period, PaymentMethodGroup.AutoRenew, country), Token);

        quote.AmountNet.ShouldBe((decimal)listed);
        quote.Vat.ShouldBe((decimal)vat);
        quote.AmountGross.ShouldBe((decimal)gross);
        (quote.AmountNet + quote.Vat).ShouldBe(quote.AmountGross);
    }
}
