using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// Calculator v3: the frying-oil rule (25 ml a serving), the whole-product portion rule (grams a serving), the note
/// matcher and the input hash that covers both.
/// </summary>
public sealed class NutritionPerServingRulesTests
{
    private static NutritionProductInput Oil(decimal? density = 0.92m, decimal? defaultAmount = null) =>
        Product(5, Food(105, Per100(900m, 0m, 0m, 100m, 0m, 0m, 0m)), density: density, densitySource: density is null ? null : DensitySource.Portion)
            with { DefaultAmountGrams = defaultAmount };

    private static NutritionProductInput Fish(decimal? portion = 175m, decimal? defaultAmount = null) =>
        Product(
            6,
            Food(106, Per100(200m, 20m, 0m, 12m, 0m, 0m, 0.1m)),
            weights: [new NutritionUnitWeightInput(Unit.Piece, 300m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)])
            with { PortionGramsPerServing = portion, DefaultAmountGrams = defaultAmount };

    private static NutritionLineInput NoteLine(int position, NutritionProductInput product, Quantity quantity, string? note) =>
        new(position, product.ProductId, quantity, false, note);

    /// <summary>A recipe of 100 g flour plus the product line under test; returns the whole result.</summary>
    private static NutritionResult With(NutritionProductInput product, Quantity quantity, string? note = null, int servings = 4)
    {
        var flour = Flour();
        var recipe = Recipe(servings, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), NoteLine(2, product, quantity, note));
        return Calculate(recipe, flour, product);
    }

    private static NutritionLineResult LineOf(NutritionProductInput product, Quantity quantity, string? note = null, int servings = 4) =>
        With(product, quantity, note, servings).Lines[1];

    // ---------------------------------------------------------------- FryingNote

    [Theory]
    [InlineData("за пържене")]
    [InlineData("ПЪРЖЕНЕТО")]
    [InlineData("запържете")]
    [InlineData("за фритюрник")]
    [InlineData("for frying")]
    [InlineData("deep-fry")]
    [InlineData("deep frying")]
    [InlineData("Fry")]
    public void FryingNote_Matches(string note) => FryingNote.Mentions(note).ShouldBeTrue();

    [Theory]
    [InlineData("stir-fry")]
    [InlineData("Stir fry")]
    [InlineData("stir-frying")]
    [InlineData("stirfry")]
    [InlineData("grated")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FryingNote_DoesNotMatch(string? note) => FryingNote.Mentions(note).ShouldBeFalse();

    // ---------------------------------------------------------------- frying oil

    [Fact]
    public void ALitreOfOil_WithAFryingNote_CountsPerServing()
    {
        var line = LineOf(Oil(), Quantity.Of(1m, Unit.Litre), "за пържене");

        line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        line.Conversion!.Grams.ShouldBe(92m); // 4 x 25 ml x 0.92
        line.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);
        line.Conversion.Quality.ShouldBe(ConversionQuality.Assumed);
        line.Nutrients!.EnergyKcal.ShouldBe(828m);
    }

    [Fact]
    public void TwoTablespoons_WithAFryingNote_KeepTheirOwnConversion()
    {
        var line = LineOf(Oil(), Quantity.Of(2m, Unit.Tablespoon), "for frying");

        line.Conversion!.Grams.ShouldBe(27.6m); // 30 ml x 0.92, under the 92 g cap
        line.Conversion.Path.ShouldBe(ConversionPath.ProfileDensity);
    }

    [Fact]
    public void AVolumeLine_OfFourHundredMlOrMore_IsCapped_WithoutANote_AndSmallerOnesAreNot()
    {
        var capped = LineOf(Oil(), Quantity.Of(500m, Unit.Millilitre));
        capped.Conversion!.Grams.ShouldBe(92m);
        capped.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);

        var edge = LineOf(Oil(), Quantity.Of(400m, Unit.Millilitre));
        edge.Conversion!.Path.ShouldBe(ConversionPath.FryingOilPerServing);

        var small = LineOf(Oil(), Quantity.Of(300m, Unit.Millilitre));
        small.Conversion!.Grams.ShouldBe(276m);
        small.Conversion.Path.ShouldBe(ConversionPath.ProfileDensity);
    }

    [Fact]
    public void TheCap_UsesTheProfileDensity()
    {
        var line = LineOf(Oil(density: 0.8m), Quantity.Of(1m, Unit.Litre), "за пържене");

        line.Conversion!.Grams.ShouldBe(80m); // 4 x 25 x 0.8
        line.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);
    }

    [Fact]
    public void TheCap_ScalesWithTheBaseServings()
    {
        LineOf(Oil(), Quantity.Of(1m, Unit.Litre), "за пържене", servings: 2).Conversion!.Grams.ShouldBe(46m);
        LineOf(Oil(), Quantity.Of(1m, Unit.Litre), "за пържене", servings: 8).Conversion!.Grams.ShouldBe(184m);
    }

    [Fact]
    public void AFryingLine_WithoutAnAmount_GetsExactlyThePerServingAmount_EvenWithADefaultAmount()
    {
        foreach (var quantity in new[] { Quantity.ToTaste, Quantity.Unspecified, new Quantity(null, null, Unit.Gram) })
        {
            var line = LineOf(Oil(defaultAmount: 30m), quantity, "за пържене");

            line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
            line.Conversion!.Grams.ShouldBe(92m);
            line.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);
            line.Conversion.Quality.ShouldBe(ConversionQuality.Assumed);
        }
    }

    [Fact]
    public void ALineWithoutAnAmount_AndWithoutAFryingNote_IsUnchanged()
    {
        var withDefault = LineOf(Oil(defaultAmount: 30m), Quantity.ToTaste, "to serve");
        withDefault.Conversion!.Grams.ShouldBe(30m);
        withDefault.Conversion.Path.ShouldBe(ConversionPath.DefaultAmount);

        var without = LineOf(Oil(), Quantity.ToTaste);
        without.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        without.Reason.ShouldBe(NutritionExclusionReason.NoAmount);
    }

    [Fact]
    public void ANonFatFood_WithAFryingNote_IsNotCapped()
    {
        var flour = Flour();
        var recipe = Recipe(4, null, NoteLine(1, flour, Quantity.Of(1m, Unit.Kilogram), "for frying"), Line(2, Egg(), Quantity.Of(1m, Unit.Piece)));

        var line = Calculate(recipe, flour, Egg()).Lines[0];

        line.Conversion!.Grams.ShouldBe(1000m);
        line.Conversion.Path.ShouldBe(ConversionPath.Mass);
    }

    [Fact]
    public void FiveHundredGramsOfButter_WithAFryingNote_IsCapped_ButWithoutOneIsNot()
    {
        var butter = Product(7, Food(107, Per100(740m, 0.5m, 0m, 82m, 0m, 0m, 0m)));

        var capped = LineOf(butter, Quantity.Of(500m, Unit.Gram), "за пържене");
        capped.Conversion!.Grams.ShouldBe(92m); // no density: 0.92
        capped.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);

        LineOf(butter, Quantity.Of(500m, Unit.Gram)).Conversion!.Path.ShouldBe(ConversionPath.Mass);
    }

    [Fact]
    public void AVolumeLine_WithoutADensity_UsesTheFallbackDensity_AndIsCapped()
    {
        var line = LineOf(Oil(density: null), Quantity.Of(1m, Unit.Litre));

        line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        line.Conversion!.Grams.ShouldBe(92m);
        line.Conversion.Path.ShouldBe(ConversionPath.FryingOilPerServing);

        // A small volume of the same product still fails for its missing density.
        var small = LineOf(Oil(density: null), Quantity.Of(300m, Unit.Millilitre));
        small.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        small.Reason.ShouldBe(NutritionExclusionReason.NoDensity);
    }

    [Fact]
    public void ANotMappedProduct_IsNotRescuedByAFryingNote()
    {
        var unmapped = Product(5, null, NutritionMatchStatus.Unmatched);

        var line = LineOf(unmapped, Quantity.Of(1m, Unit.Litre), "за пържене");

        line.Outcome.ShouldBe(NutritionLineOutcome.Excluded);
        line.Conversion!.Succeeded.ShouldBeFalse();
        NutritionCalculator.IsFryingFat(NoteLine(2, unmapped, Quantity.Of(1m, Unit.Litre), "за пържене"), unmapped).ShouldBeFalse();
    }

    [Fact]
    public void AFryingLine_NeverMakesAHighRecipe()
    {
        var result = With(Oil(), Quantity.Of(1m, Unit.Litre), "за пържене");

        result.Status.ShouldBe(NutritionStatus.Medium);
    }

    // ---------------------------------------------------------------- whole-product portion

    [Fact]
    public void Pieces_OfAProductWithAPortion_WeighServingsTimesThePortion_AndWinOverTheUnitWeight()
    {
        var line = LineOf(Fish(), Quantity.Of(2m, Unit.Piece));

        line.Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        line.Conversion!.Grams.ShouldBe(700m); // 4 x 175, not 2 x 300
        line.Conversion.Path.ShouldBe(ConversionPath.PortionPerServing);
        line.Conversion.Quality.ShouldBe(ConversionQuality.Assumed);
    }

    [Fact]
    public void ALineWithoutAnAmount_UsesThePortion_BeforeTheDefaultAmount()
    {
        foreach (var quantity in new[] { Quantity.ToTaste, Quantity.Unspecified, new Quantity(null, null, Unit.Gram) })
        {
            var line = LineOf(Fish(defaultAmount: 50m), quantity);

            line.Conversion!.Grams.ShouldBe(700m);
            line.Conversion.Path.ShouldBe(ConversionPath.PortionPerServing);
        }
    }

    [Fact]
    public void AMassLine_IgnoresThePortion()
    {
        var line = LineOf(Fish(), Quantity.Of(500m, Unit.Gram));

        line.Conversion!.Grams.ShouldBe(500m);
        line.Conversion.Path.ShouldBe(ConversionPath.Mass);
    }

    [Fact]
    public void BelowOneServing_ThePortionRuleIsSkipped()
    {
        var piece = UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), Fish(), baseServings: 0);
        piece.Grams.ShouldBe(600m);
        piece.Path.ShouldBe(ConversionPath.UnitWeight);

        UnitToGrams.Convert(Quantity.ToTaste, Fish(defaultAmount: 50m), baseServings: 0).Path.ShouldBe(ConversionPath.DefaultAmount);
    }

    [Fact]
    public void Convert_WithTheDefaultServings_GivesOneServing()
    {
        var conversion = UnitToGrams.Convert(Quantity.Of(1m, Unit.Piece), Fish());

        conversion.Grams.ShouldBe(175m);
        conversion.Path.ShouldBe(ConversionPath.PortionPerServing);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void AZeroOrNegativePortion_IsIgnored(double portion)
    {
        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), Fish((decimal)portion), 4).Path.ShouldBe(ConversionPath.UnitWeight);
    }

    [Fact]
    public void ARecipeWithAPortionLine_IsNeverHigh()
    {
        With(Fish(), Quantity.Of(2m, Unit.Piece)).Status.ShouldBe(NutritionStatus.Medium);
    }

    // ---------------------------------------------------------------- hash

    private static byte[] Hash(NutritionProductInput product, Quantity quantity, string? note)
    {
        var flour = Flour();
        var recipe = Recipe(4, null, Line(1, flour, Quantity.Of(100m, Unit.Gram)), NoteLine(2, product, quantity, note));
        return NutritionInputHash.Compute(recipe, ProductMap(flour, product));
    }

    [Fact]
    public void TheHash_ChangesWithThePortion()
    {
        var none = Hash(Fish(portion: null), Quantity.Of(2m, Unit.Piece), null);
        var p175 = Hash(Fish(175m), Quantity.Of(2m, Unit.Piece), null);

        p175.ShouldNotBe(none);
        Hash(Fish(200m), Quantity.Of(2m, Unit.Piece), null).ShouldNotBe(p175);
        Hash(Fish(175.00m), Quantity.Of(2m, Unit.Piece), null).ShouldBe(p175);
    }

    [Fact]
    public void TheHash_ChangesWhenTheFryingDecisionFlips_ButNotOnARewordThatKeepsIt()
    {
        var quantity = Quantity.Of(2m, Unit.Tablespoon);
        var plain = Hash(Oil(), quantity, "to serve");

        var frying = Hash(Oil(), quantity, "за пържене");
        frying.ShouldNotBe(plain);
        Hash(Oil(), quantity, "for frying").ShouldBe(frying);
        Hash(Oil(), quantity, "needed for deep-frying the fish").ShouldBe(frying);
        Hash(Oil(), quantity, "stir-fry").ShouldBe(plain);
        Hash(Oil(), quantity, null).ShouldBe(plain);
    }
}
