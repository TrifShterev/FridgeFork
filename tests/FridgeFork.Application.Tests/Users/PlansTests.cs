using FridgeFork.Application.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The plan wire values (<see cref="PlanChoice"/>), what is requestable and the default plan period. Prices: <see cref="GetPlansHandlerTests"/>.</summary>
public sealed class PlansTests
{
    [Theory]
    [InlineData(PlanChoice.Free, RequestedPlan.None)]
    [InlineData(PlanChoice.ProMonthly, RequestedPlan.ProMonthly)]
    [InlineData(PlanChoice.ProYearly, RequestedPlan.ProYearly)]
    [InlineData(PlanChoice.PremiumMonthly, RequestedPlan.PremiumMonthly)]
    [InlineData(PlanChoice.PremiumYearly, RequestedPlan.PremiumYearly)]
    public void AChoice_MapsToTheStoredRequest(PlanChoice choice, RequestedPlan stored) =>
        choice.ToRequestedPlan().ShouldBe(stored);

    [Theory]
    [InlineData(PlanChoice.BusinessMonthly)]
    [InlineData(PlanChoice.BusinessYearly)]
    public void ABusinessChoice_IsPriceOnly_NeverRequestable_AndMapsToNoStoredRequest(PlanChoice choice)
    {
        choice.IsRequestable().ShouldBeFalse();
        choice.ToRequestedPlan().ShouldBe(RequestedPlan.None);
    }

    [Theory]
    [InlineData(PlanChoice.Free)]
    [InlineData(PlanChoice.ProMonthly)]
    [InlineData(PlanChoice.ProYearly)]
    [InlineData(PlanChoice.PremiumMonthly)]
    [InlineData(PlanChoice.PremiumYearly)]
    public void EveryConsumerChoice_IsRequestable(PlanChoice choice) => choice.IsRequestable().ShouldBeTrue();

    [Fact]
    public void AnUndefinedChoice_IsNotRequestable() => ((PlanChoice)99).IsRequestable().ShouldBeFalse();

    [Fact]
    public void TheDefaultPlanExpiry_IsOneMonthOrOneYear_OrNothing()
    {
        var from = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.Zero);

        RequestedPlan.ProMonthly.DefaultProExpiry(from).ShouldBe(new DateTimeOffset(2026, 2, 28, 12, 0, 0, TimeSpan.Zero));
        RequestedPlan.ProYearly.DefaultProExpiry(from).ShouldBe(new DateTimeOffset(2027, 1, 31, 12, 0, 0, TimeSpan.Zero));
        RequestedPlan.PremiumMonthly.DefaultProExpiry(from).ShouldBe(from.AddMonths(1));
        RequestedPlan.PremiumYearly.DefaultProExpiry(from).ShouldBe(from.AddYears(1));
        RequestedPlan.None.DefaultProExpiry(from).ShouldBeNull();
    }
}
