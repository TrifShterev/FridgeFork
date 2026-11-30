using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>GET /plans "incl. VAT" estimates: round(net x (1 + rate / 100), 2), half away from zero.</summary>
public sealed class PlansInclVatTests
{
    [Fact]
    public void TheDefaults_AddFinnishVat_ToEveryPlan()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.DisplayVatRatePercent.ShouldBe(25.5m);
        plans.ProMonthly.PriceInclVat.ShouldBe(6.26m);            // 4.99 * 1.255 = 6.26245
        plans.ProYearly.PriceInclVat.ShouldBe(67.63m);            // 53.89 * 1.255 = 67.63195
        plans.ProYearly.MonthlyEquivalentInclVat.ShouldBe(5.63m); // 4.49 * 1.255 = 5.63495
    }

    [Theory]
    [InlineData(10, 0, 10.00)]
    [InlineData(10, 24, 12.40)]
    [InlineData(0.01, 25.5, 0.01)]   // 0.012550 -> 0.01
    [InlineData(1.99, 25.5, 2.50)]   // 2.49745 -> 2.50
    [InlineData(0.50, 1, 0.51)]      // 0.505 -> midpoint rounds away from zero
    public void TheInclVatPrice_IsRoundedHalfAwayFromZero(double net, double rate, double expected)
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { MonthlyPrice = (decimal)net, DisplayVatRatePercent = (decimal)rate });

        plans.ProMonthly.PriceInclVat.ShouldBe((decimal)expected);
    }

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(500, 100)]
    public void AVatRateOutsideZeroToOneHundred_IsClamped(double configured, double used)
    {
        var plans = GetPlansHandler.Compute(new PlansOptions { DisplayVatRatePercent = (decimal)configured });

        plans.DisplayVatRatePercent.ShouldBe((decimal)used);
    }

    [Fact]
    public void CheckoutEnabled_FollowsTheBillingOption()
    {
        GetPlansHandler.Compute(new PlansOptions()).CheckoutEnabled.ShouldBeFalse();
        GetPlansHandler.Compute(new PlansOptions(), billing: new BillingOptions { CheckoutEnabled = true }).CheckoutEnabled.ShouldBeTrue();
    }

    [Fact]
    public void PremiumYearly_InclVat_IsTheFixedYearlyPriceWithVat()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions());

        plans.PremiumYearly.Price.ShouldBe(1068m);
        plans.PremiumYearly.PriceInclVat.ShouldBe(1340.34m); // 1068 * 1.255
    }
}
