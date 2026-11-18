using FridgeFork.Application.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The Premium prices and plan choices: <c>GET /plans</c>, the requestable plans and the period a request asks for.</summary>
public sealed class PremiumPlansTests
{
    [Fact]
    public void TheDefaults_GiveTheDocumentedPremiumPrices()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.PremiumMonthly.Plan.ShouldBe(PlanChoice.PremiumMonthly);
        plans.PremiumMonthly.Price.ShouldBe(99m);
        plans.PremiumMonthly.Period.ShouldBe("month");
        plans.PremiumMonthly.MonthlyEquivalent.ShouldBe(99m);
        plans.PremiumMonthly.DiscountPercent.ShouldBe(0m);

        plans.PremiumYearly.Plan.ShouldBe(PlanChoice.PremiumYearly);
        plans.PremiumYearly.Price.ShouldBe(1068m);
        plans.PremiumYearly.Period.ShouldBe("year");
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(89m);
        plans.PremiumYearly.DiscountPercent.ShouldBe(10m);
    }

    [Fact]
    public void PremiumYearly_IsExactlyEightyNineAMonth_AndATwelveMonthPrice_OfTenSixtyEight()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.PremiumYearly.Price.ShouldBe(89m * 12m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(89m);
    }

    [Fact]
    public void PremiumYearly_FixedPrice_DoesNotFollowThePremiumMonthlyPrice()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { PremiumMonthlyPrice = 12m });

        plans.PremiumYearly.Price.ShouldBe(1068m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(89m);
    }

    [Fact]
    public void PremiumYearly_FixedPrice_DiscountIsComputedFromTheMonthlyPrice()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { PremiumYearlyMonthlyPrice = 80m });

        plans.PremiumYearly.Price.ShouldBe(960m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(80m);
        plans.PremiumYearly.DiscountPercent.ShouldBe(19m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    public void PremiumYearly_WithoutAFixedPrice_UsesTheYearlyDiscountLikePro(double? fixedPrice)
    {
        var plans = GetPlansHandler.Compute(new PlansOptions
        {
            PremiumYearlyMonthlyPrice = fixedPrice is { } f ? (decimal)f : null,
        });

        plans.PremiumYearly.Price.ShouldBe(1069.20m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(89.10m);
        plans.PremiumYearly.DiscountPercent.ShouldBe(10m);
    }

    [Fact]
    public void TheDefaults_KeepTheProPricesUnchanged()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.ProMonthly.Price.ShouldBe(4.99m);
        plans.ProYearly.Price.ShouldBe(53.89m);
        plans.ProYearly.MonthlyEquivalent.ShouldBe(4.49m);
    }

    [Fact]
    public void ConfiguredPremiumPrice_IsFollowedAndDoesNotTouchPro()
    {
        // Without the fixed yearly price (the fallback): the yearly discount applies to the configured monthly price.
        var plans = GetPlansHandler.Compute(new PlansOptions { PremiumMonthlyPrice = 12m, PremiumYearlyMonthlyPrice = null });

        plans.PremiumMonthly.Price.ShouldBe(12m);
        plans.PremiumYearly.Price.ShouldBe(129.60m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(10.80m);
        plans.ProMonthly.Price.ShouldBe(4.99m);
    }

    [Fact]
    public void ConfiguredYearlyDiscount_AppliesToPremiumToo()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { YearlyDiscountPercent = 0m, PremiumYearlyMonthlyPrice = null });

        plans.PremiumYearly.Price.ShouldBe(1188m);
        plans.PremiumYearly.DiscountPercent.ShouldBe(0m);
        plans.PremiumYearly.MonthlyEquivalent.ShouldBe(99m);
    }

    [Theory]
    [InlineData(PlanChoice.PremiumMonthly, RequestedPlan.PremiumMonthly)]
    [InlineData(PlanChoice.PremiumYearly, RequestedPlan.PremiumYearly)]
    [InlineData(PlanChoice.ProMonthly, RequestedPlan.ProMonthly)]
    [InlineData(PlanChoice.ProYearly, RequestedPlan.ProYearly)]
    [InlineData(PlanChoice.Free, RequestedPlan.None)]
    public void ToRequestedPlan_MapsEachChoiceToItsStoredRequest(PlanChoice choice, RequestedPlan expected) =>
        choice.ToRequestedPlan().ShouldBe(expected);

    [Theory]
    [InlineData(PlanChoice.Free)]
    [InlineData(PlanChoice.ProMonthly)]
    [InlineData(PlanChoice.ProYearly)]
    [InlineData(PlanChoice.PremiumMonthly)]
    [InlineData(PlanChoice.PremiumYearly)]
    public void EveryDefinedChoice_IsRequestable(PlanChoice choice) => choice.IsRequestable().ShouldBeTrue();

    [Fact]
    public void AnUndefinedChoice_IsNotRequestable() => ((PlanChoice)99).IsRequestable().ShouldBeFalse();

    [Fact]
    public void PremiumMonthly_AsksForOneMonth_PremiumYearly_ForOneYear()
    {
        var from = new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

        RequestedPlan.PremiumMonthly.DefaultProExpiry(from).ShouldBe(from.AddMonths(1));
        RequestedPlan.PremiumYearly.DefaultProExpiry(from).ShouldBe(from.AddYears(1));
        RequestedPlan.None.DefaultProExpiry(from).ShouldBeNull();
    }
}
