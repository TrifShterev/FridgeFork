using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Billing;

public class WithdrawalRequest : Entity
{
    public Guid? SubscriptionId { get; set; }
    public Guid? UserId { get; set; }
    public WithdrawalChannel Channel { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? ContractRef { get; set; }
    public WithdrawalStatus Status { get; set; }
    public decimal? CompensationAmount { get; set; }
    public decimal? RefundAmount { get; set; }

    /// <summary>Inputs and rule outcomes of the calculation, as JSON.</summary>
    public string? CalculationJson { get; set; }
    public DateTime? AckSentAt { get; set; }
    public DateTime? RefundDueBy { get; set; }
}
