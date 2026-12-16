using System.Collections;
using System.Reflection;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// Reaches into the fake provider's state for the cases its public surface cannot produce: an unpaid kitchen proration
/// invoice, a paid invoice inside an already paid period, and a provider status that differs from the last webhook.
/// Tests only; the fake itself is not changed.
/// </summary>
internal static class FakeGatewayProbe
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static Dictionary<string, InvoiceSnapshot> Invoices(FakePaymentGateway fake) =>
        (Dictionary<string, InvoiceSnapshot>)typeof(FakePaymentGateway).GetField("_invoices", Private)!.GetValue(fake)!;

    private static IDictionary Subscriptions(FakePaymentGateway fake) =>
        (IDictionary)typeof(FakePaymentGateway).GetField("_subscriptions", Private)!.GetValue(fake)!;

    /// <summary>The invoice as the provider holds it now.</summary>
    public static InvoiceSnapshot Invoice(this FakePaymentGateway fake, string invoiceId) => Invoices(fake)[invoiceId];

    /// <summary>Makes an invoice unpaid (a failed charge), as Stripe holds one while it retries.</summary>
    public static void MakeUnpaid(this FakePaymentGateway fake, string invoiceId) =>
        Invoices(fake)[invoiceId] = Invoices(fake)[invoiceId] with { Paid = false, PaymentRef = null, PaidAt = null };

    /// <summary>Makes an invoice paid again (the retry or the hosted page finally collected it).</summary>
    public static void MakePaid(this FakePaymentGateway fake, string invoiceId, DateTime paidAt) =>
        Invoices(fake)[invoiceId] = Invoices(fake)[invoiceId] with { Paid = true, PaymentRef = "pi_probe_" + invoiceId, PaidAt = paidAt };

    /// <summary>The open (unpaid) invoice id of a provider subscription.</summary>
    public static string OpenInvoiceOf(this FakePaymentGateway fake, string providerSubscriptionId)
    {
        var sub = Subscriptions(fake)[providerSubscriptionId]!;
        return (string)sub.GetType().GetProperty("OpenInvoiceId")!.GetValue(sub)!;
    }

    /// <summary>Adds an invoice the fake never made.</summary>
    public static void AddInvoice(this FakePaymentGateway fake, InvoiceSnapshot invoice) => Invoices(fake)[invoice.InvoiceId] = invoice;

    /// <summary>Sets the provider-side subscription status (the state a later <c>customer.subscription.updated</c> reads back).</summary>
    public static void SetStatus(this FakePaymentGateway fake, string providerSubscriptionId, ProviderSubscriptionStatus status)
    {
        var sub = Subscriptions(fake)[providerSubscriptionId]!;
        sub.GetType().GetProperty("Status")!.SetValue(sub, status);
    }
}
