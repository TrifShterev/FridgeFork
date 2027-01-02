using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

/// <summary>The "start now" box state at checkout. Append-only, except linking SubscriptionId and ConfirmationSentAt.</summary>
public class ImmediateStartConsent : Entity
{
    public Guid UserId { get; set; }
    public string? CheckoutId { get; set; }
    public bool Ticked { get; set; }

    /// <summary>The box's default when shown. True means pre-ticked, so it is not an express request.</summary>
    public bool InitiallyTicked { get; set; }
    public DateTime ConsentedAt { get; set; }
    public string WordingVersion { get; set; } = string.Empty;
    public string WordingTextHash { get; set; } = string.Empty;
    public Language Language { get; set; }
    public BillingTier Tier { get; set; }
    public BillingPeriod Period { get; set; }
    public decimal QuotedGross { get; set; }
    public string Currency { get; set; } = "EUR";

    /// <summary>Personal data: anonymised on account erase.</summary>
    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
    public Guid? SubscriptionId { get; set; }

    /// <summary>Proof the art. 8(7)(b) durable-medium confirmation was sent.</summary>
    public DateTime? ConfirmationSentAt { get; set; }

    /// <summary>
    /// When a sender claimed the contract confirmation e-mail. An old claim without <see cref="ConfirmationSentAt"/> counts
    /// as abandoned.
    /// </summary>
    public DateTime? ConfirmationClaimedAt { get; set; }
}
