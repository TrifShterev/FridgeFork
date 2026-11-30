using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Provider tax-set-up errors: 503 tax-not-configured (localized, no Retry-After); other provider errors stay 502.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class TaxNotConfiguredTests(SqlServerFixture database) : BillingTestBase(database)
{
    private Exception? _quoteFault;
    private Exception? _checkoutFault;

    private Task StartWithFaultsAsync() =>
        StartBillingAsync(configureServices: services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(provider => new FaultyGateway(provider.GetRequiredService<FakePaymentGateway>(), this));
        });

    public static TheoryData<string, string> Languages() => new()
    {
        { "bg", "Плащането временно не е достъпно." },
        { "en", "Checkout is temporarily unavailable." },
        { "fi", "Maksaminen ei ole tilapäisesti käytettävissä." },
    };

    [Theory]
    [MemberData(nameof(Languages))]
    public async Task AQuoteThatThrowsTaxNotConfigured_Is503_WithTheCode_ALocalizedTitle_AndNoRetryAfter(string lang, string title)
    {
        await StartWithFaultsAsync();
        var (_, session) = await ConsumerAsync();
        _quoteFault = new PaymentTaxNotConfiguredException("Stripe tax is not configured (stripe_tax_inactive).");

        using var response = await App.PostAsync($"{Quote}?lang={lang}", new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);

        await AssertTaxProblemAsync(response, title);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public async Task ACheckoutThatThrowsTaxNotConfigured_Is503_WithTheCode_ALocalizedTitle_AndNoRetryAfter(string lang, string title)
    {
        await StartWithFaultsAsync();
        var (_, session) = await ConsumerAsync();
        var quote = await QuoteAsync(session.AccessToken);
        _checkoutFault = new PaymentTaxNotConfiguredException();

        using var response = await App.PostAsync(
            $"{Checkout}?lang={lang}",
            new { plan = "proYearly", methodGroup = "autoRenew", country = "FI", startNow = true, wordingVersion = quote.GetProperty("wordingVersion").GetString() },
            session.AccessToken);

        await AssertTaxProblemAsync(response, title);
    }

    [Fact]
    public async Task APlainProviderException_StaysA502_OnTheQuote_AndOnTheCheckout()
    {
        await StartWithFaultsAsync();
        var (_, session) = await ConsumerAsync();
        var quote = await QuoteAsync(session.AccessToken);
        _quoteFault = new PaymentProviderException();
        _checkoutFault = new PaymentProviderException();

        using var quoteResponse = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);
        var quoteProblem = await quoteResponse.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        quoteProblem.GetProperty("code").GetString().ShouldBe("payment-provider-error");

        _quoteFault = null;
        using var checkoutResponse = await App.PostAsync(
            Checkout,
            new { plan = "proYearly", methodGroup = "autoRenew", country = "FI", startNow = true, wordingVersion = quote.GetProperty("wordingVersion").GetString() },
            session.AccessToken);
        await checkoutResponse.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
    }

    private static async Task AssertTaxProblemAsync(HttpResponseMessage response, string title)
    {
        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "tax-not-configured");
        problem.GetProperty("code").GetString().ShouldBe("tax-not-configured");
        problem.GetProperty("title").GetString().ShouldBe(title);
        response.Headers.Contains("Retry-After").ShouldBeFalse();
    }

    private sealed class FaultyGateway(IPaymentGateway inner, TaxNotConfiguredTests faults) : IPaymentGateway
    {
        public PaymentProvider Provider => inner.Provider;

        public Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken) =>
            inner.GetOrCreateCustomerAsync(customer, knownCustomerId, cancellationToken);

        public Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken) =>
            faults._quoteFault is { } fault ? throw fault : inner.QuoteAsync(request, cancellationToken);

        public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken) =>
            faults._checkoutFault is { } fault ? throw fault : inner.CreateCheckoutAsync(request, cancellationToken);

        public Task<CheckoutSnapshot?> GetCheckoutAsync(string checkoutId, CancellationToken cancellationToken) =>
            inner.GetCheckoutAsync(checkoutId, cancellationToken);

        public Task<InvoiceSnapshot?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken) =>
            inner.GetInvoiceAsync(invoiceId, cancellationToken);

        public Task<SubscriptionSnapshot?> GetSubscriptionAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
            inner.GetSubscriptionAsync(providerSubscriptionId, cancellationToken);

        public Task<SubscriptionSnapshot> CancelAtPeriodEndAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
            inner.CancelAtPeriodEndAsync(providerSubscriptionId, cancellationToken);

        public Task<SubscriptionSnapshot> ResumeAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
            inner.ResumeAsync(providerSubscriptionId, cancellationToken);

        public Task<SubscriptionSnapshot> CancelNowAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
            inner.CancelNowAsync(providerSubscriptionId, cancellationToken);

        public Task<SubscriptionSnapshot> ChangeTierAsync(string providerSubscriptionId, BillingTier tier, BillingPeriod period, CancellationToken cancellationToken) =>
            inner.ChangeTierAsync(providerSubscriptionId, tier, period, cancellationToken);

        public Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken) =>
            inner.RefundAsync(paymentRef, amount, currency, refundId, cancellationToken);

        public Task<IReadOnlyList<GatewayRefund>> ListRefundsAsync(string paymentRef, CancellationToken cancellationToken) =>
            inner.ListRefundsAsync(paymentRef, cancellationToken);

        public PaymentEvent ParseWebhook(string body, string? signature) => inner.ParseWebhook(body, signature);
    }
}
