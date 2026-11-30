using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Provider faults in the withdrawal: the notice is never lost, a retry completes it once, with the first receipt time.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class WithdrawalResumeTests(SqlServerFixture database) : BillingTestBase(database)
{
    private readonly Faults _faults = new();

    private Task StartWithFaultsAsync() =>
        StartBillingAsync(configureServices: services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(provider => new FaultyGateway(provider.GetRequiredService<FakePaymentGateway>(), _faults));
        });

    [Fact]
    public async Task WhenCancelNowThrows_TheNoticeStaysReceived_AndTheNextCallCompletesItOnce_ThenIsAlreadyReceived()
    {
        await StartWithFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;

        _faults.ThrowOnCancelNow = true;
        using var first = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var firstReceipt = await JsonOfAsync(first);
        firstReceipt.GetProperty("status").GetString().ShouldBe("received");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        var ackAt = (await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token))).AckSentAt;
        ackAt.ShouldNotBeNull();
        var mails = MailTo(user.Email).Count();

        _faults.ThrowOnCancelNow = false;
        using var second = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var secondReceipt = await JsonOfAsync(second);

        secondReceipt.GetProperty("status").GetString().ShouldBe("refunded");
        secondReceipt.GetProperty("receivedAt").GetDateTimeOffset().ShouldBe(firstReceipt.GetProperty("receivedAt").GetDateTimeOffset());
        (await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token))).AckSentAt.ShouldBe(ackAt, "no second acknowledgement");
        MailTo(user.Email).Count().ShouldBeLessThanOrEqualTo(mails + 1, "at most the refund notice follows");
        (await RefundsAsync(subscription.Id)).Sum(r => r.Amount).ShouldBe(paid);

        var refundCount = (await RefundsAsync(subscription.Id)).Count;
        using var third = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        (await JsonOfAsync(third)).GetProperty("alreadyReceived").GetBoolean().ShouldBeTrue();
        (await RefundsAsync(subscription.Id)).Count.ShouldBe(refundCount, "no new refund");
    }

    [Fact]
    public async Task WhenTheRefundThrows_TheReservationStaysPending_AndTheRetryReusesTheSameRefund()
    {
        await StartWithFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;

        _faults.ThrowOnRefund = true;
        using var first = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        (await JsonOfAsync(first)).GetProperty("status").GetString().ShouldBe("received");
        var pending = (await RefundsAsync(subscription.Id)).Single();
        pending.Status.ShouldBe(RefundStatus.Pending);
        pending.Amount.ShouldBe(paid);

        _faults.ThrowOnRefund = false;
        using var second = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        (await JsonOfAsync(second)).GetProperty("status").GetString().ShouldBe("refunded");

        var refunds = await RefundsAsync(subscription.Id);
        refunds.Count.ShouldBe(1, "the same refund row is reused");
        refunds[0].Id.ShouldBe(pending.Id);
        refunds[0].Status.ShouldBe(RefundStatus.Succeeded);
        (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).RefundedAmount.ShouldBe(paid);
    }

    private sealed class Faults
    {
        public volatile bool ThrowOnCancelNow;
        public volatile bool ThrowOnRefund;
    }

    /// <summary>The fake gateway with switchable provider failures.</summary>
    private sealed class FaultyGateway(IPaymentGateway inner, Faults faults) : IPaymentGateway
    {
        public PaymentProvider Provider => inner.Provider;

        public Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken) =>
            inner.GetOrCreateCustomerAsync(customer, knownCustomerId, cancellationToken);

        public Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken) => inner.QuoteAsync(request, cancellationToken);

        public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken) =>
            inner.CreateCheckoutAsync(request, cancellationToken);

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
            faults.ThrowOnCancelNow ? throw new PaymentProviderException() : inner.CancelNowAsync(providerSubscriptionId, cancellationToken);

        public Task<SubscriptionSnapshot> ChangeTierAsync(string providerSubscriptionId, BillingTier tier, BillingPeriod period, CancellationToken cancellationToken) =>
            inner.ChangeTierAsync(providerSubscriptionId, tier, period, cancellationToken);

        public Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken) =>
            faults.ThrowOnRefund ? throw new PaymentProviderException() : inner.RefundAsync(paymentRef, amount, currency, refundId, cancellationToken);

        public Task<IReadOnlyList<GatewayRefund>> ListRefundsAsync(string paymentRef, CancellationToken cancellationToken) =>
            inner.ListRefundsAsync(paymentRef, cancellationToken);

        public PaymentEvent ParseWebhook(string body, string? signature) => inner.ParseWebhook(body, signature);
    }
}
