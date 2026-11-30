using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>Proportionate compensation (CRD art. 14(3)): pure math, rounded down to the cent (in the consumer's favour).</summary>
public sealed class WithdrawalCompensationTests
{
    private static readonly DateTime Start = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    public static TheoryData<decimal, int, TimeSpan> Cases()
    {
        var data = new TheoryData<decimal, int, TimeSpan>();
        // Pro monthly / yearly and Premium monthly / yearly gross amounts, each over a 30-day and a 365-day period.
        foreach (var paid in new[] { 6.26m, 67.63m, 124.25m, 1068m })
        {
            foreach (var days in new[] { 30, 365 })
            {
                foreach (var elapsed in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromDays(3), new TimeSpan(13, 23, 0, 0) })
                {
                    data.Add(paid, days, elapsed);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void CompensationPlusRefund_EqualsPaid_AndCompensationIsRoundedDownToTheCent(decimal paid, int periodDays, TimeSpan elapsed)
    {
        var end = Start.AddDays(periodDays);

        var result = WithdrawalCompensation.Calculate(paid, Start, end, Start, Start + elapsed);

        (result.Compensation + result.Refund).ShouldBe(paid);
        result.Compensation.ShouldBeGreaterThanOrEqualTo(0m);
        result.Compensation.ShouldBeLessThanOrEqualTo(paid);
        result.Compensation.ShouldBe(Math.Round(result.Compensation, 2));
        var exact = paid * elapsed.Ticks / (end - Start).Ticks;
        result.Compensation.ShouldBeLessThanOrEqualTo(exact, "never above the exact proportion");
        (exact - result.Compensation).ShouldBeLessThan(0.01m);
        if (elapsed == TimeSpan.Zero)
        {
            result.Compensation.ShouldBe(0m);
            result.Refund.ShouldBe(paid);
        }
    }

    [Fact]
    public void ThreeDaysOfAThirtyDayMonth_IsATenthOfTheAmount()
    {
        var result = WithdrawalCompensation.Calculate(100m, Start, Start.AddDays(30), Start, Start.AddDays(3));

        result.Compensation.ShouldBe(10m);
        result.Refund.ShouldBe(90m);
        result.Fraction.ShouldBe(0.1m);
    }

    [Fact]
    public void Rounding_GoesDown()
    {
        // 10 * 1/3 = 3.3333: down to 3.33, refund 6.67.
        var result = WithdrawalCompensation.Calculate(10m, Start, Start.AddDays(3), Start, Start.AddDays(1));
        result.Compensation.ShouldBe(3.33m);
        result.Refund.ShouldBe(6.67m);

        // 10 * 2/3 = 6.6666: down to 6.66 (not 6.67).
        WithdrawalCompensation.Calculate(10m, Start, Start.AddDays(3), Start, Start.AddDays(2)).Compensation.ShouldBe(6.66m);
    }

    [Fact]
    public void ALeapYearFebruary_UsesTheRealPeriodLength()
    {
        var start = new DateTime(2028, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var leap = WithdrawalCompensation.Calculate(29m, start, new DateTime(2028, 3, 1, 0, 0, 0, DateTimeKind.Utc), start, start.AddDays(1));
        // 1/29 is not exact in decimal: 29 x 0.0344827586... floors to 0.99 (a cent in the consumer favour, never above).
        leap.Compensation.ShouldBeInRange(0.99m, 1m);

        var plainStart = new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var plain = WithdrawalCompensation.Calculate(28m, plainStart, new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), plainStart, plainStart.AddDays(1));
        plain.Compensation.ShouldBeInRange(0.99m, 1m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void NothingPaid_MeansNothingToCompensateOrRefund(int paid)
    {
        var result = WithdrawalCompensation.Calculate(paid, Start, Start.AddDays(30), Start, Start.AddDays(3));

        result.Compensation.ShouldBe(0m);
        result.Refund.ShouldBe(0m);
    }

    [Fact]
    public void AZeroLengthPeriod_GivesNoCompensation_AndTheFullRefund()
    {
        var result = WithdrawalCompensation.Calculate(50m, Start, Start, Start, Start.AddDays(1));

        result.Compensation.ShouldBe(0m);
        result.Refund.ShouldBe(50m);
    }

    [Fact]
    public void ANoticeBeforeTheServiceStarted_GivesNoCompensation()
    {
        var result = WithdrawalCompensation.Calculate(50m, Start, Start.AddDays(30), Start.AddDays(5), Start.AddDays(2));

        result.Compensation.ShouldBe(0m);
        result.Refund.ShouldBe(50m);
    }

    [Fact]
    public void ANoticeAfterThePeriodEnd_IsClampedToTheWholeAmount()
    {
        var result = WithdrawalCompensation.Calculate(50m, Start, Start.AddDays(30), Start, Start.AddDays(90));

        result.Compensation.ShouldBe(50m);
        result.Refund.ShouldBe(0m);
        result.Fraction.ShouldBe(1m);
    }
}
