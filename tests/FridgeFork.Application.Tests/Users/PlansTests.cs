using FridgeFork.Application.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The Pro prices (<c>GET /plans</c>): the yearly price and its monthly equivalent, in decimals, never in floating point.</summary>
public sealed class PlansTests
{
    [Fact]
    public void TheDefaults_GiveTheDocumentedPrices()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.Currency.ShouldBe("EUR");
        plans.ProMonthly.Plan.ShouldBe(PlanChoice.ProMonthly);
        plans.ProMonthly.Price.ShouldBe(4.99m);
        plans.ProMonthly.Period.ShouldBe("month");
        plans.ProMonthly.MonthlyEquivalent.ShouldBe(4.99m);
        plans.ProMonthly.DiscountPercent.ShouldBe(0m);
        plans.ProYearly.Plan.ShouldBe(PlanChoice.ProYearly);
        plans.ProYearly.Price.ShouldBe(53.89m);
        plans.ProYearly.Period.ShouldBe("year");
        plans.ProYearly.MonthlyEquivalent.ShouldBe(4.49m);
        plans.ProYearly.DiscountPercent.ShouldBe(10m);
    }

    [Theory]
    [InlineData(4.99, 10, 53.89, 4.49)]
    [InlineData(4.99, 0, 59.88, 4.99)]
    [InlineData(4.99, 100, 0.00, 0.00)]
    [InlineData(10.00, 10, 108.00, 9.00)]
    [InlineData(2.99, 10, 32.29, 2.69)]   // 32.292 -> 32.29; 32.29 / 12 = 2.6908 -> 2.69
    [InlineData(0.01, 0, 0.12, 0.01)]
    public void TheYearlyPrice_IsTwelveMonthsLessTheDiscount_RoundedToCents(double monthly, double discount, double yearly, double perMonth)
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { MonthlyPrice = (decimal)monthly, YearlyDiscountPercent = (decimal)discount });

        plans.ProYearly.Price.ShouldBe((decimal)yearly);
        plans.ProYearly.MonthlyEquivalent.ShouldBe((decimal)perMonth);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(150, 100)]
    public void ADiscountOutsideZeroToOneHundred_IsClamped(double configured, double used)
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { YearlyDiscountPercent = (decimal)configured });

        plans.ProYearly.DiscountPercent.ShouldBe((decimal)used);
    }

    [Fact]
    public void ACustomCurrency_IsPassedThrough() =>
        GetPlansHandler.Compute(new PlansOptions { Currency = "BGN" }).Currency.ShouldBe("BGN");

    [Fact]
    public void TheHandler_ServesTheConfiguredOptions() =>
        new GetPlansHandler(new PlansOptions { MonthlyPrice = 10m }).Handle().ProMonthly.Price.ShouldBe(10m);

    // ---- the plan wire values and the default Pro period

    [Theory]
    [InlineData(PlanChoice.Free, RequestedPlan.None)]
    [InlineData(PlanChoice.ProMonthly, RequestedPlan.ProMonthly)]
    [InlineData(PlanChoice.ProYearly, RequestedPlan.ProYearly)]
    public void AChoice_MapsToTheStoredRequest(PlanChoice choice, RequestedPlan stored) =>
        choice.ToRequestedPlan().ShouldBe(stored);

    [Fact]
    public void TheDefaultProExpiry_IsOneMonthOrOneYear_OrNothing()
    {
        var from = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.Zero);

        RequestedPlan.ProMonthly.DefaultProExpiry(from).ShouldBe(new DateTimeOffset(2026, 2, 28, 12, 0, 0, TimeSpan.Zero));
        RequestedPlan.ProYearly.DefaultProExpiry(from).ShouldBe(new DateTimeOffset(2027, 1, 31, 12, 0, 0, TimeSpan.Zero));
        RequestedPlan.None.DefaultProExpiry(from).ShouldBeNull();
    }
}
