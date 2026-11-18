using FridgeFork.Application.Kitchen;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// The planner's calendar rules: "today" is the latest calendar date on Earth (UTC+14), the last plannable day is today
/// plus the plan's horizon, and a range counts both of its ends.
/// </summary>
public sealed class MealPlanRulesTests
{
    [Theory]
    // 09:59 UTC is still the 15th in UTC+14 at 23:59.
    [InlineData("2026-11-15T09:59:00Z", "2026-11-15")]
    // 10:00 UTC is already the 16th at UTC+14.
    [InlineData("2026-11-15T10:00:00Z", "2026-11-16")]
    [InlineData("2026-12-31T23:30:00Z", "2027-01-01")]
    [InlineData("2026-06-01T00:00:00Z", "2026-06-01")]
    public void Today_IsTheDateAtUtcPlusFourteen(string utc, string expected) =>
        MealPlanRules.Today(DateTimeOffset.Parse(utc)).ShouldBe(DateOnly.Parse(expected));

    [Fact]
    public void Today_UsesTheInstantNotTheCallersOffset()
    {
        // The same instant written with a +05:00 offset is still the same instant.
        var utc = DateTimeOffset.Parse("2026-11-15T10:00:00Z");
        var local = utc.ToOffset(TimeSpan.FromHours(5));

        MealPlanRules.Today(local).ShouldBe(MealPlanRules.Today(utc));
    }

    [Theory]
    [InlineData(14, "2026-11-30")]
    [InlineData(0, "2026-11-16")]
    [InlineData(366, "2027-11-17")]
    public void LastPlannableDate_IsTodayPlusTheHorizon(int daysAhead, string expected) =>
        MealPlanRules.LastPlannableDate(daysAhead, DateTimeOffset.Parse("2026-11-15T10:00:00Z")).ShouldBe(DateOnly.Parse(expected));

    [Fact]
    public void LastPlannableDate_NullHorizon_IsNoLimit() =>
        MealPlanRules.LastPlannableDate(null, DateTimeOffset.Parse("2026-11-15T10:00:00Z")).ShouldBeNull();

    [Fact]
    public void LastPlannableDate_NegativeHorizon_CountsAsToday() =>
        MealPlanRules.LastPlannableDate(-5, DateTimeOffset.Parse("2026-11-15T10:00:00Z")).ShouldBe(new DateOnly(2026, 11, 16));

    [Theory]
    [InlineData("2026-11-15", "2026-11-15", 1)]
    [InlineData("2026-11-15", "2026-11-21", 7)]
    [InlineData("2026-02-28", "2026-03-01", 2)]
    [InlineData("2028-02-28", "2028-03-01", 3)]
    public void Days_CountsBothEnds(string from, string to, int expected) =>
        MealPlanRules.Days(DateOnly.Parse(from), DateOnly.Parse(to)).ShouldBe(expected);

    [Fact]
    public void TheFixedRules_AreTheSpecifiedValues()
    {
        MealPlanRules.MaxRangeDays.ShouldBe(100);
        MealPlanRules.MaxEntriesPerDay.ShouldBe(20);
        MealPlanRules.MaxServings.ShouldBe(24);
        MealPlanRules.MaxPosition.ShouldBe(10_000);
        MealPlanRules.MinDate.ShouldBe(new DateOnly(2000, 1, 1));
        MealPlanRules.MaxDate.ShouldBe(new DateOnly(2100, 12, 31));
    }
}
