using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary><see cref="RecipeReviewPolicy"/>: when an Admin acceptance covers flagged nutrition (recipe review plan section 3.2).</summary>
public sealed class RecipeReviewPolicyTests
{
    private const RecipeReviewRules Dominant = RecipeReviewRules.DominantLine;
    private const RecipeReviewRules Energy = RecipeReviewRules.EnergyPerServing;
    private const RecipeReviewRules Density = RecipeReviewRules.EnergyDensity;
    private const RecipeReviewRules OutOfRange = RecipeReviewRules.OutOfRange;

    [Theory]
    [InlineData(PlausibilityRule.EnergyPerServing, RecipeReviewRules.EnergyPerServing)]
    [InlineData(PlausibilityRule.EnergyDensity, RecipeReviewRules.EnergyDensity)]
    [InlineData(PlausibilityRule.DominantLine, RecipeReviewRules.DominantLine)]
    [InlineData(PlausibilityRule.OutOfRange, RecipeReviewRules.OutOfRange)]
    public void EveryRule_HasItsStoredFlag(PlausibilityRule rule, RecipeReviewRules flag)
    {
        RecipeReviewPolicy.FlagOf(rule).ShouldBe(flag);
        RecipeReviewPolicy.RulesIn(flag).ShouldBe([rule]);
    }

    [Theory]
    [InlineData(Dominant | Energy, Dominant, true)] // fewer rules than accepted
    [InlineData(Dominant | Energy, Energy, true)]
    [InlineData(Dominant, Dominant, true)]
    [InlineData(Dominant, Dominant | Energy, false)] // a new rule
    [InlineData(Dominant, Density, false)] // another rule
    public void AnAcceptance_CoversTheSameOrFewerRules_Only(RecipeReviewRules accepted, RecipeReviewRules fired, bool covered) =>
        RecipeReviewPolicy.IsAccepted(fired, 600m, new RecipeReviewAcceptance(accepted, 600m)).ShouldBe(covered);

    [Theory]
    [InlineData(600, 600, true)]
    [InlineData(600, 660, true)] // exactly +10 %
    [InlineData(600, 660.001, false)]
    [InlineData(600, 540, true)] // exactly -10 %
    [InlineData(600, 539.999, false)]
    [InlineData(0, 0, true)]
    [InlineData(0, 0.499, true)] // still rounds to 0 kcal
    [InlineData(0, 0.5, false)]
    public void TheEnergyPerServing_MayMoveTenPercent(double accepted, double now, bool covered)
    {
        var acceptance = new RecipeReviewAcceptance(Dominant, (decimal)accepted);

        RecipeReviewPolicy.IsAccepted(Dominant, (decimal)now, acceptance).ShouldBe(covered);
        RecipeReviewPolicy.NeedsReview(Dominant, (decimal)now, acceptance).ShouldBe(!covered);
    }

    [Theory]
    [InlineData(OutOfRange, 600.0)]
    [InlineData(OutOfRange | Dominant, 600.0)]
    [InlineData(Dominant, null)] // Unavailable: no energy value
    public void OutOfRange_AndUnavailable_AreNeverAccepted(RecipeReviewRules fired, double? kcal)
    {
        var now = (decimal?)kcal;
        var everything = new RecipeReviewAcceptance(Dominant | Energy | Density | OutOfRange, 600m);

        RecipeReviewPolicy.CanAccept(fired, now).ShouldBeFalse();
        RecipeReviewPolicy.IsAccepted(fired, now, everything).ShouldBeFalse();
        RecipeReviewPolicy.NeedsReview(fired, now, everything).ShouldBeTrue();
    }

    [Fact]
    public void WithoutAFiredRule_NothingNeedsReview_AndNothingCanBeAccepted()
    {
        RecipeReviewPolicy.NeedsReview(RecipeReviewRules.None, 600m, null).ShouldBeFalse();
        RecipeReviewPolicy.CanAccept(RecipeReviewRules.None, 600m).ShouldBeFalse();
    }

    [Fact]
    public void WithoutAnAcceptance_AFiredRule_NeedsReview() => RecipeReviewPolicy.NeedsReview(Dominant, 600m, null).ShouldBeTrue();

    [Theory]
    [InlineData(null, 600.0)]
    [InlineData(Dominant, null)]
    public void AHalfStoredAcceptance_IsNone(RecipeReviewRules? rules, double? kcal) =>
        RecipeReviewAcceptance.From(rules, (decimal?)kcal).ShouldBeNull();

    [Theory]
    [InlineData(1000.0, 3, 333.333)]
    [InlineData(2000.0, 3, 666.667)]
    [InlineData(1000.0, 0, null)]
    [InlineData(null, 4, null)]
    public void KcalPerServing_IsRoundedToThreeDecimals(double? total, int servings, double? expected) =>
        RecipeReviewPolicy.KcalPerServing((decimal?)total, servings).ShouldBe((decimal?)expected);
}
