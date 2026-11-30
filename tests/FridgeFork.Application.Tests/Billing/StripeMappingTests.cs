using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The pure Stripe -> domain mappings (webhook event kinds, payment methods, refund and subscription statuses).</summary>
public sealed class StripeMappingTests
{
    [Theory]
    [InlineData("checkout.session.completed", PaymentEventKind.CheckoutCompleted)]
    [InlineData("checkout.session.async_payment_succeeded", PaymentEventKind.CheckoutAsyncPaymentSucceeded)]
    [InlineData("checkout.session.async_payment_failed", PaymentEventKind.CheckoutAsyncPaymentFailed)]
    [InlineData("payment_intent.succeeded", PaymentEventKind.PaymentSucceeded)]
    [InlineData("invoice.paid", PaymentEventKind.InvoicePaid)]
    [InlineData("invoice.payment_failed", PaymentEventKind.InvoicePaymentFailed)]
    [InlineData("customer.subscription.updated", PaymentEventKind.SubscriptionUpdated)]
    [InlineData("customer.subscription.deleted", PaymentEventKind.SubscriptionDeleted)]
    [InlineData("charge.refunded", PaymentEventKind.ChargeRefunded)]
    [InlineData("refund.created", PaymentEventKind.RefundUpdated)]
    [InlineData("refund.updated", PaymentEventKind.RefundUpdated)]
    [InlineData("refund.failed", PaymentEventKind.RefundUpdated)]
    [InlineData("customer.created", PaymentEventKind.Ignored)]
    [InlineData("", PaymentEventKind.Ignored)]
    public void KindOf_MapsTheHandledEvents_AndIgnoresTheRest(string type, PaymentEventKind expected) =>
        StripePaymentGateway.KindOf(type).ShouldBe(expected);

    [Theory]
    [InlineData("card", PaymentMethodType.Card)]
    [InlineData("klarna", PaymentMethodType.Klarna)]
    [InlineData("sepa_debit", PaymentMethodType.SepaDebit)]
    [InlineData("mobilepay", PaymentMethodType.MobilePay)]
    [InlineData("customer_balance", PaymentMethodType.BankTransfer)]
    [InlineData("bank_transfer", PaymentMethodType.BankTransfer)]
    public void MethodOf_MapsTheSupportedMethods(string type, PaymentMethodType expected) =>
        StripePaymentGateway.MethodOf(type).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("paypal")]
    public void MethodOf_ReturnsNull_ForUnknownOrMissing(string? type) => StripePaymentGateway.MethodOf(type).ShouldBeNull();

    [Theory]
    [InlineData("succeeded", RefundStatus.Succeeded)]
    [InlineData("failed", RefundStatus.Failed)]
    [InlineData("canceled", RefundStatus.Failed)]
    [InlineData("pending", RefundStatus.Pending)]
    [InlineData("requires_action", RefundStatus.Pending)]
    [InlineData(null, RefundStatus.Pending)]
    [InlineData("something-new", RefundStatus.Pending)]
    public void StatusOf_MapsRefundStatuses_WithPendingAsTheFallback(string? status, RefundStatus expected) =>
        StripePaymentGateway.StatusOf(status).ShouldBe(expected);

    [Theory]
    [InlineData("trialing", ProviderSubscriptionStatus.Trialing)]
    [InlineData("active", ProviderSubscriptionStatus.Active)]
    [InlineData("past_due", ProviderSubscriptionStatus.PastDue)]
    [InlineData("unpaid", ProviderSubscriptionStatus.PastDue)]
    [InlineData("incomplete", ProviderSubscriptionStatus.Incomplete)]
    [InlineData("canceled", ProviderSubscriptionStatus.Ended)]
    [InlineData("incomplete_expired", ProviderSubscriptionStatus.Ended)]
    [InlineData("paused", ProviderSubscriptionStatus.Other)]
    [InlineData(null, ProviderSubscriptionStatus.Other)]
    public void StatusOfSubscription_MapsTheProviderStatuses(string? status, ProviderSubscriptionStatus expected) =>
        StripePaymentGateway.StatusOfSubscription(status).ShouldBe(expected);
}
