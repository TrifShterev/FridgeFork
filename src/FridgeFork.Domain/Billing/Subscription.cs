using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

/// <summary>A paid plan contract. UserId has no foreign key: billing records outlive the account (accounting retention).</summary>
public class Subscription : Entity
{
    public Guid UserId { get; set; }
    public PaymentProvider Provider { get; set; }
    public string? ProviderCustomerId { get; set; }

    /// <summary>Unique when set; null for prepaid (one-off payment) purchases.</summary>
    public string? ProviderSubscriptionId { get; set; }
    public string? ProviderCheckoutId { get; set; }
    public RenewalMode RenewalMode { get; set; }
    public PaymentMethodType PaymentMethodType { get; set; }

    /// <summary>Deferred start (box unticked): the withdrawal deadline. Null when service starts at once.</summary>
    public DateTime? ServiceStartsAt { get; set; }
    public BillingTier Tier { get; set; }
    public BillingPeriod Period { get; set; }
    public SubscriptionStatus Status { get; set; }
    public DateTime ContractConcludedAt { get; set; }
    public DateTime? ServiceStartedAt { get; set; }
    public DateTime? CurrentPeriodStart { get; set; }
    public DateTime? CurrentPeriodEnd { get; set; }
    public DateTime? CanceledAt { get; set; }
    public DateTime? WithdrawalDeadline { get; set; }

    /// <summary>The organization a Business subscription belongs to; null for personal plans. No foreign key (billing outlives the organization).</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Seats (kitchens) for a Business subscription; 1 for personal plans.</summary>
    public int Quantity { get; set; } = 1;

    /// <summary>When the free trial ends; null when there was no trial.</summary>
    public DateTime? TrialEndsAt { get; set; }

    /// <summary>The price list the subscription was bought at.</summary>
    public PriceRegion Region { get; set; } = PriceRegion.Europe;

    /// <summary>UTC time a renewal or first invoice payment failed; cleared when the invoice is paid or the subscription ends.</summary>
    public DateTime? PaymentFailedAt { get; set; }

    /// <summary>Provider invoice id of the failed payment, so the e-mail is sent once per failed invoice.</summary>
    public string? PaymentFailedInvoiceId { get; set; }
}
