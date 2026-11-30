using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

/// <summary>Records that the renewal reminder "DaysBefore days before the end" was claimed for a subscription (unique per pair).</summary>
public class RenewalReminderClaim : Entity
{
    public Guid SubscriptionId { get; set; }
    public int DaysBefore { get; set; }
    public DateTime ClaimedAt { get; set; }
}
