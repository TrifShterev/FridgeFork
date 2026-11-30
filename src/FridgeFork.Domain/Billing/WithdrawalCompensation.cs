namespace FridgeFork.Domain.Billing;

public sealed record WithdrawalCompensationResult(
    decimal PaidGross,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    DateTime ServiceStartedAtUtc,
    DateTime NoticeAtUtc,
    decimal Fraction,
    decimal Compensation,
    decimal Refund);

/// <summary>Proportionate compensation (CRD art. 14(3)). Pure math: whether it may be deducted is decided by the application's rule gates.</summary>
public static class WithdrawalCompensation
{
    public static WithdrawalCompensationResult Calculate(
        decimal paidGross, DateTime periodStartUtc, DateTime periodEndUtc, DateTime serviceStartedAtUtc, DateTime noticeAtUtc)
    {
        var paid = paidGross < 0 ? 0 : paidGross;
        var periodTicks = periodEndUtc.Ticks - periodStartUtc.Ticks;

        if (paid <= 0 || periodTicks <= 0 || noticeAtUtc <= serviceStartedAtUtc)
        {
            return new(paidGross, periodStartUtc, periodEndUtc, serviceStartedAtUtc, noticeAtUtc, 0m, 0m, paid);
        }

        var elapsedTicks = Math.Clamp(noticeAtUtc.Ticks - serviceStartedAtUtc.Ticks, 0L, periodTicks);
        var fraction = (decimal)elapsedTicks / periodTicks;

        // Round down to the cent: in the consumer's favour.
        var compensation = Math.Floor(paid * fraction * 100m) / 100m;
        compensation = Math.Min(Math.Max(compensation, 0m), paid);
        return new(paidGross, periodStartUtc, periodEndUtc, serviceStartedAtUtc, noticeAtUtc, fraction, compensation, paid - compensation);
    }
}
