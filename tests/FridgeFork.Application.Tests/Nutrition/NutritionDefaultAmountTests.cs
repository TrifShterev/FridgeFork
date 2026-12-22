using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// Calculator v2: the product's default amount per line for lines without an amount ("to taste", unspecified, null amount):
/// conversion path and quality, the interaction with the negligible rule and the status, and the input hash.
/// </summary>
public sealed class NutritionDefaultAmountTests
{
    /// <summary>Sunflower oil: 900 kcal, 100 g fat, mapped Confirmed, optionally with a default amount.</summary>
    private static NutritionProductInput Oil(decimal? defaultAmount, bool negligible = false, NutritionMatchStatus status = NutritionMatchStatus.Confirmed) =>
        Product(5, Food(105, Per100(900m, 0m, 0m, 100m, 0m, 0m, 0m)), status, negligible) with { DefaultAmountGrams = defaultAmount };

    private static NutritionLineResult OilLine(NutritionProductInput oil, Quantity quantity, bool optional = false)
    {
        var flour = Flour();
        var recipe = Recipe(4, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), Line(2, oil, quantity, optional));
        return Calculate(recipe, flour, oil).Lines[1];
    }

    public static TheoryData<Quantity> NoAmountQuantities() => new()
    {
        { Quantity.ToTaste },
        { Quantity.Unspecified },
        { new Quantity(null, null, Unit.Gram) },
    };

    [Theory]
    [MemberData(nameof(NoAmountQuantities))]
    public void ALineWithoutAnAmount_UsesTheDefault_AsAssumed(Quantity quantity)
    {
        var line = OilLine(Oil(25m), quantity);

        line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        line.Conversion!.Grams.ShouldBe(25m);
        line.Conversion.Path.ShouldBe(ConversionPath.DefaultAmount);
        line.Conversion.Quality.ShouldBe(ConversionQuality.Assumed);
        line.Conversion.IsHighGrade.ShouldBeFalse();
        line.Nutrients!.EnergyKcal.ShouldBe(225m); // 25 g x 9 kcal
    }

    [Fact]
    public void WithoutADefault_TheLineIsStillNoAmount()
    {
        var line = OilLine(Oil(null), Quantity.ToTaste);

        line.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        line.Reason.ShouldBe(NutritionExclusionReason.NoAmount);
        line.Conversion!.Failure.ShouldBe(ConversionFailure.NoAmount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ADefaultOfZeroOrLess_IsIgnored(double value)
    {
        var line = OilLine(Oil((decimal)value), Quantity.ToTaste);

        line.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        line.Reason.ShouldBe(NutritionExclusionReason.NoAmount);
    }

    [Fact]
    public void ARealAmount_IgnoresTheDefault()
    {
        var grams = OilLine(Oil(25m), Quantity.Of(10m, Unit.Gram));
        grams.Conversion!.Grams.ShouldBe(10m);
        grams.Conversion.Path.ShouldNotBe(ConversionPath.DefaultAmount);
        grams.Conversion.Quality.ShouldBe(ConversionQuality.Exact);

        // A volume line without a density stays NoDensity: the default does not rescue a line that has an amount.
        var volume = OilLine(Oil(25m), Quantity.Of(1m, Unit.Tablespoon));
        volume.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        volume.Reason.ShouldBe(NutritionExclusionReason.NoDensity);
        volume.Conversion!.Failure.ShouldBe(ConversionFailure.NoDensity);
    }

    [Fact]
    public void UnitToGrams_NullProduct_AndNoAmount_StillFails()
    {
        UnitToGrams.Convert(Quantity.ToTaste, null).Failure.ShouldBe(ConversionFailure.NoAmount);
        UnitToGrams.Convert(Quantity.Unspecified, Oil(12.5m)).Grams.ShouldBe(12.5m);
    }

    [Fact]
    public void ARecipeWhoseOnlyNonHighLineIsAssumed_IsMedium_NeverHigh()
    {
        var flour = Flour();
        var oil = Oil(25m);

        var withDefault = Calculate(Recipe(4, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), Line(2, oil, Quantity.ToTaste)), flour, oil);
        withDefault.Status.ShouldBe(NutritionStatus.Medium);
        withDefault.LinesCalculated.ShouldBe(2);
        withDefault.Excluded.ShouldBeEmpty();

        var real = Calculate(Recipe(4, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), Line(2, oil, Quantity.Of(25m, Unit.Gram))), flour, oil);
        real.Status.ShouldBe(NutritionStatus.High);
    }

    [Fact]
    public void ANegligibleProductWithADefaultAndAUsableMapping_IsCalculated()
    {
        var line = OilLine(Oil(2m, negligible: true), Quantity.ToTaste);

        line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        line.Conversion!.Quality.ShouldBe(ConversionQuality.Assumed);
        line.Nutrients!.EnergyKcal.ShouldBe(18m);
    }

    [Fact]
    public void ANegligibleProductWithADefaultButNoMatch_IsNegligible()
    {
        var product = Product(5, null, NutritionMatchStatus.Unmatched, negligible: true) with { DefaultAmountGrams = 2m };

        var line = OilLine(product, Quantity.ToTaste);

        line.Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        line.Reason.ShouldBeNull();
    }

    [Fact]
    public void ANotNegligibleProductWithADefaultButUnmapped_IsExcludedNotMapped()
    {
        var product = Product(5, null, NutritionMatchStatus.Unmatched) with { DefaultAmountGrams = 20m };

        var line = OilLine(product, Quantity.ToTaste);

        line.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        line.Reason.ShouldBe(NutritionExclusionReason.NotMapped);
    }

    [Fact]
    public void AnOptionalLine_NeverCounts_EvenWithADefault()
    {
        var line = OilLine(Oil(25m), Quantity.ToTaste, optional: true);

        line.Outcome.ShouldBe(NutritionLineOutcome.Optional);
        line.Conversion.ShouldBeNull();
        line.Nutrients.ShouldBeNull();
    }

    [Fact]
    public void TheCalculationVersion_IsThree() => NutritionCalculator.Version.ShouldBe(3);

    [Fact]
    public void TheInputHash_ChangesWhenOnlyTheDefaultAmountChanges()
    {
        byte[] Hash(decimal? amount)
        {
            var flour = Flour();
            var oil = Oil(amount);
            return NutritionInputHash.Compute(
                Recipe(4, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), Line(2, oil, Quantity.ToTaste)),
                ProductMap(flour, oil));
        }

        var none = Hash(null);
        var twenty = Hash(20m);

        twenty.ShouldNotBe(none);
        Hash(25m).ShouldNotBe(twenty);
        Hash(20.00m).ShouldBe(twenty);
    }
}
