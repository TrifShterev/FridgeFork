using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The 14-day window: end of day 14 in Helsinki, a weekend rolls to Monday.</summary>
public sealed class WithdrawalWindowTests
{
    private static readonly TimeZoneInfo Helsinki = TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki");

    private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    private static DateTime EndOfLocalDay(int y, int m, int d) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Unspecified).AddDays(1).AddTicks(-1), Helsinki);

    [Fact]
    public void AWeekdayDeadline_IsTheLastTickOfDay14InHelsinki()
    {
        // Mon 2026-11-02 + 14 = Mon 2026-11-16 (EET).
        var deadline = WithdrawalWindow.Deadline(Utc(2026, 11, 2, 9), 14, Helsinki);

        deadline.ShouldBe(EndOfLocalDay(2026, 11, 16));
        deadline.Kind.ShouldBe(DateTimeKind.Utc);
    }

    [Fact]
    public void TheBoundaryInstant_IsOpen_AndOneTickLaterIsClosed()
    {
        var concluded = Utc(2026, 11, 2, 9);
        var deadline = WithdrawalWindow.Deadline(concluded, 14, Helsinki);

        WithdrawalWindow.IsOpen(concluded, deadline, 14, Helsinki).ShouldBeTrue();
        WithdrawalWindow.IsOpen(concluded, deadline.AddTicks(1), 14, Helsinki).ShouldBeFalse();
    }

    [Fact]
    public void ALateEveningUtcConclusion_CountsTheHelsinkiDay()
    {
        // 22:30 UTC on Mon 2026-11-02 is already Tue 2026-11-03 in Helsinki: day 14 = Tue 2026-11-17.
        WithdrawalWindow.Deadline(Utc(2026, 11, 2, 22, 30), 14, Helsinki).ShouldBe(EndOfLocalDay(2026, 11, 17));
    }

    [Fact]
    public void ASaturdayDay14_RollsToMonday() =>
        // Sat 2026-10-31 + 14 = Sat 2026-11-14 -> Mon 2026-11-16.
        WithdrawalWindow.Deadline(Utc(2026, 10, 31, 10), 14, Helsinki).ShouldBe(EndOfLocalDay(2026, 11, 16));

    [Fact]
    public void ASundayDay14_RollsToMonday() =>
        // Sun 2026-11-01 + 14 = Sun 2026-11-15 -> Mon 2026-11-16.
        WithdrawalWindow.Deadline(Utc(2026, 11, 1, 10), 14, Helsinki).ShouldBe(EndOfLocalDay(2026, 11, 16));

    [Fact]
    public void SpringForward_2026_03_29_TheDeadlineUsesTheSummerOffset()
    {
        // Sun 2026-03-22 + 14 = Sun 2026-04-05 -> Mon 2026-04-06, in EEST (UTC+3): 20:59:59.9999999 UTC.
        var deadline = WithdrawalWindow.Deadline(Utc(2026, 3, 22, 10), 14, Helsinki);

        deadline.ShouldBe(new DateTime(2026, 4, 6, 20, 59, 59, DateTimeKind.Utc).AddTicks(9_999_999));
    }

    [Fact]
    public void SpringForward_ADay14OnTheChangeDay_RollsToMondayAndEndsAtTheLocalDayEnd()
    {
        // Sun 2026-03-15 + 14 = Sun 2026-03-29 (clocks go forward) -> Mon 2026-03-30.
        var deadline = WithdrawalWindow.Deadline(Utc(2026, 3, 15, 10), 14, Helsinki);
        var local = TimeZoneInfo.ConvertTimeFromUtc(deadline, Helsinki);

        local.Date.ShouldBe(new DateTime(2026, 3, 30));
        local.TimeOfDay.ShouldBe(TimeSpan.FromDays(1) - TimeSpan.FromTicks(1));
    }

    [Fact]
    public void FallBack_2026_10_25_TheDeadlineUsesTheWinterOffset()
    {
        // Mon 2026-10-12 (EEST) + 14 = Mon 2026-10-26 (EET, UTC+2): 21:59:59.9999999 UTC.
        var deadline = WithdrawalWindow.Deadline(Utc(2026, 10, 12, 10), 14, Helsinki);

        deadline.ShouldBe(new DateTime(2026, 10, 26, 21, 59, 59, DateTimeKind.Utc).AddTicks(9_999_999));
    }

    [Fact]
    public void FallBack_ADay14OnTheChangeDay_IsASunday_AndRollsToMonday()
    {
        // Sun 2026-10-11 + 14 = Sun 2026-10-25 (the 25-hour day) -> Mon 2026-10-26.
        var deadline = WithdrawalWindow.Deadline(Utc(2026, 10, 11, 10), 14, Helsinki);

        TimeZoneInfo.ConvertTimeFromUtc(deadline, Helsinki).Date.ShouldBe(new DateTime(2026, 10, 26));
    }
}
