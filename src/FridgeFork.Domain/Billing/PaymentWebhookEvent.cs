using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

/// <summary>One received provider event. The unique ProviderEventId makes processing idempotent.</summary>
public class PaymentWebhookEvent : Entity
{
    public string ProviderEventId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? Error { get; set; }
}
