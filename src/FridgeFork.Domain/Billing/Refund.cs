using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

public class Refund : Entity
{
    public Guid PaymentId { get; set; }
    public RefundKind Kind { get; set; }
    public decimal Amount { get; set; }
    public string? Reason { get; set; }

    /// <summary>Admin user id, or null for the customer's own withdrawal.</summary>
    public Guid? InitiatedBy { get; set; }

    /// <summary>Unique when set.</summary>
    public string? ProviderRefundId { get; set; }
    public RefundStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}
