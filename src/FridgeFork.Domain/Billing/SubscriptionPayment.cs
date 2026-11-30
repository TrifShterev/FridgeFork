using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

public class SubscriptionPayment : Entity
{
    public Guid SubscriptionId { get; set; }

    /// <summary>Unique when set (Stripe invoice id, or a payment-intent id for prepaid).</summary>
    public string? ProviderInvoiceId { get; set; }
    public string? ProviderPaymentRef { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public DateTime PaidAt { get; set; }
    public decimal AmountNet { get; set; }
    public decimal Vat { get; set; }
    public decimal AmountGross { get; set; }
    public string Currency { get; set; } = "EUR";
    public decimal RefundedAmount { get; set; }

    /// <summary>The first payment of the contract (the only one a withdrawal covers).</summary>
    public bool IsInitial { get; set; }
}
