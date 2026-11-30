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
}
