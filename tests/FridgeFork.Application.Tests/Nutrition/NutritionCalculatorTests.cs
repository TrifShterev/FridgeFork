using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// The recipe nutrition calculator: the worked examples of the nutrition plan (checked by hand from the factors),
/// status rules, exclusion reasons and the plausibility guard.
/// </summary>
public sealed class NutritionCalculatorTests
{
    // ---------------------------------------------------------------- products used by several tests

    private static NutritionProductInput Oil(DensitySource? densitySource = DensitySource.Portion) =>
        Product(5, Food(105, Per100(900m, 0m, 0m, 100m, 0m, 0m, 0m), "fineli"), density: 0.92m, densitySource: densitySource);

    /// <summary>A НЦОЗА-like milk: 64.3 kcal, sugars not analysed, DL 103 g. Suggested mapping.</summary>
    private static NutritionProductInput Milk(NutritionMatchStatus status = NutritionMatchStatus.Suggested) =>
        Product(4, Food(103, Per100(64.3m, 3.2m, 4.7m, 3.6m, 0m, null, 0.1m), "ncpha", false, false, false, Dl(103m)), status);

    private static NutritionProductInput Generic(int id, decimal kcal, string source = "fineli", decimal? sugars = 0m, decimal fat = 0m) =>
        Product(id, Food(1000 + id, Per100(kcal, 1m, 1m, fat, 0m, sugars, 0m), source));

    private static NutritionRecipeInput WorkedExampleA(int? finalWeight = null) =>
        Recipe(
            4,
            finalWeight,
            Line(1, Flour(), Quantity.Of(2m, Unit.TeaCup)),
            Line(2, Egg(), Quantity.Range(2m, 3m, Unit.Piece)),
            Line(3, Salt(), Quantity.ToTaste),
            Line(4, Flour(), Quantity.Of(2m, Unit.Tablespoon), optional: true));

    // ---------------------------------------------------------------- worked example (a)

    [Fact]
    public void ExampleA_FlourEggsSalt_IsHigh_WithTheHandCalculatedValues()
    {
        var result = Calculate(WorkedExampleA(), Flour(), Egg(), Salt());

        // Flour: 2 teacups = 400 ml, DL portion 55 g per 100 ml -> 220 g -> 220/100 * 342 = 752.4 kcal.
        // Eggs: 2-3 pieces -> 2.5 * 55 = 137.5 g -> 1.375 * 142.5 = 195.9375 kcal. Salt to taste: negligible.
        result.Status.ShouldBe(NutritionStatus.High);
        result.CalcVersion.ShouldBe(NutritionCalculator.Version);
        result.Total!.EnergyKcal.ShouldBe(948.338m);
        result.PerServing!.EnergyKcal.ShouldBe(237.084m);
        result.Total.SugarsG.ShouldBe(2.888m); // 2.2 + 0.6875 = 2.8875, rounded away from zero
        result.Total.ProteinG.ShouldBe(39.188m); // 22 + 17.1875 = 39.1875, rounded away from zero
        result.TotalGrams.ShouldBe(357.5m);
        result.LinesTotal.ShouldBe(3);
        result.LinesCalculated.ShouldBe(3);
        result.NeedsReview.ShouldBeFalse();
        result.Plausibility.ShouldBeEmpty();
        result.Per100G.ShouldBeNull();
        result.Excluded.ShouldBeEmpty();
        result.BaseServings.ShouldBe(4);
        result.SourceCodes.ShouldBe(["fineli"]);
    }

    [Fact]
    public void ExampleA_OnlyTheOptionalLine_GoesToExcludedJson()
    {
        var result = Calculate(WorkedExampleA(), Flour(), Egg(), Salt());

        var excluded = NutritionExcludedJson.Deserialize(NutritionExcludedJson.Serialize(result));

        excluded.ShouldBe([new NutritionExcludedLine(4, Id(1), NutritionExclusionReason.Optional)]);
        result.OptionalExcluded.ShouldHaveSingleItem().Position.ShouldBe(4);
    }

    [Fact]
    public void ExampleA_LineOutcomes_ArePerLineInPositionOrder()
    {
        var result = Calculate(WorkedExampleA(), Flour(), Egg(), Salt());

        result.Lines.Select(l => l.Outcome).ShouldBe(
        [
            NutritionLineOutcome.Calculated,
            NutritionLineOutcome.Calculated,
            NutritionLineOutcome.Negligible,
            NutritionLineOutcome.Optional,
        ]);
        result.Lines[0].Conversion!.Grams.ShouldBe(220m);
        result.Lines[0].Conversion!.Path.ShouldBe(ConversionPath.PortionDensity);
        result.Lines[1].Conversion!.Grams.ShouldBe(137.5m);
        result.Lines[1].Conversion!.Path.ShouldBe(ConversionPath.PiecePortion);
        result.Lines[0].EnergyShare!.Value.ShouldBe(0.7934m, 0.0001m);
        result.Lines[0].FoodId.ShouldBe(Id(101));
        result.Lines[2].FoodId.ShouldBeNull();
        result.Lines[3].Conversion.ShouldBeNull();
        result.Lines[3].Reason.ShouldBe(NutritionExclusionReason.Optional);
    }

    [Fact]
    public void ExampleA_TheHashInTheResult_IsTheInputHash()
    {
        var recipe = WorkedExampleA();
        var products = ProductMap(Flour(), Egg(), Salt());

        var result = NutritionCalculator.Calculate(recipe, products);

        result.InputHash.Length.ShouldBe(32);
        NutritionInputHash.AreEqual(result.InputHash, NutritionInputHash.Compute(recipe, products)).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- worked example (b)

    [Fact]
    public void ExampleB_FinalWeight_GivesPer100G()
    {
        var result = Calculate(WorkedExampleA(500), Flour(), Egg(), Salt());

        result.Per100G!.EnergyKcal.ShouldBe(189.668m); // 948.3375 / 5
        result.Per100G.SugarsG.ShouldBe(0.578m); // 2.8875 / 5 = 0.5775
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void FinalWeightOfZeroOrLess_GivesNoPer100G(int finalWeight) =>
        Calculate(WorkedExampleA(finalWeight), Flour(), Egg(), Salt()).Per100G.ShouldBeNull();

    // ---------------------------------------------------------------- worked example (c)

    [Fact]
    public void ExampleC_SuggestedMilkWithoutSugars_IsMedium_AndTheRecipesSugarsAreNull()
    {
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(250m, Unit.Gram)),
            Line(2, Egg(), Quantity.Of(2m, Unit.Piece)),
            Line(3, Milk(), Quantity.Of(500m, Unit.Millilitre)));

        var result = Calculate(recipe, Flour(), Egg(), Milk());

        // Milk: 500 ml * 1.03 g/ml = 515 g * 0.643 = 331.145 kcal; flour 855; eggs 110 g -> 156.75. Total 1342.895.
        result.Status.ShouldBe(NutritionStatus.Medium);
        result.Total!.EnergyKcal.ShouldBe(1342.895m);
        result.Lines[2].EnergyShare!.Value.ShouldBe(0.2466m, 0.0001m); // milk is about 24.7 % of the energy
        result.Total.SugarsG.ShouldBeNull();
        result.PerServing!.SugarsG.ShouldBeNull();
        result.Total.ProteinG.ShouldNotBeNull();
        result.SourceCodes.ShouldBe(["fineli", "ncpha"]);
    }

    // ---------------------------------------------------------------- worked example (d)

    [Fact]
    public void ExampleD_UnspecifiedOil_OfFourRequiredLines_IsLow_With25PercentExcluded()
    {
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(250m, Unit.Gram)),
            Line(2, Egg(), Quantity.Of(2m, Unit.Piece)),
            Line(3, Oil(), Quantity.Unspecified),
            Line(4, Salt(), Quantity.Of(1m, Unit.Teaspoon)));

        var result = Calculate(recipe, Flour(), Egg(), Oil(), Salt());

        result.Status.ShouldBe(NutritionStatus.Low);
        result.LinesTotal.ShouldBe(4);
        result.LinesCalculated.ShouldBe(3); // flour, eggs and the negligible salt
        var excluded = result.Excluded.ShouldHaveSingleItem();
        excluded.Position.ShouldBe(3);
        excluded.Reason.ShouldBe(NutritionExclusionReason.NoAmount);
        result.Total.ShouldNotBeNull();
        result.Total.EnergyKcal.ShouldBe(1011.75m); // 855 + 156.75
        result.Lines[3].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
    }

    [Fact]
    public void ExampleD_WithoutTheSaltLine_OneOfThreeRequiredLinesIsTooMany_Unavailable()
    {
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(250m, Unit.Gram)),
            Line(2, Egg(), Quantity.Of(2m, Unit.Piece)),
            Line(3, Oil(), Quantity.Unspecified));

        var result = Calculate(recipe, Flour(), Egg(), Oil());

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        result.Total.ShouldBeNull();
        result.PerServing.ShouldBeNull();
        result.Per100G.ShouldBeNull();
        result.Excluded.ShouldHaveSingleItem().Reason.ShouldBe(NutritionExclusionReason.NoAmount);
        result.LinesTotal.ShouldBe(3);
        result.LinesCalculated.ShouldBe(2);
    }

    [Theory]
    // required lines, excluded lines, expected status: Low needs at most 2 excluded and at most 25 % of the required lines.
    [InlineData(4, 1, NutritionStatus.Low)]
    [InlineData(3, 1, NutritionStatus.Unavailable)]
    [InlineData(8, 2, NutritionStatus.Low)]
    [InlineData(7, 2, NutritionStatus.Unavailable)]
    [InlineData(12, 3, NutritionStatus.Unavailable)]
    [InlineData(40, 3, NutritionStatus.Unavailable)]
    [InlineData(5, 0, NutritionStatus.High)]
    public void ExcludedLines_DecideLowOrUnavailable(int required, int excludedCount, NutritionStatus expected)
    {
        var lines = new List<NutritionLineInput>();
        for (var i = 1; i <= required - excludedCount; i++)
        {
            lines.Add(Line(i, Flour(), Quantity.Of(100m, Unit.Gram)));
        }

        for (var i = required - excludedCount + 1; i <= required; i++)
        {
            lines.Add(Line(i, Oil(), Quantity.Unspecified));
        }

        var result = Calculate(Recipe(4, null, [.. lines]), Flour(), Oil());

        result.Status.ShouldBe(expected);
        result.Excluded.Count.ShouldBe(excludedCount);
        result.LinesTotal.ShouldBe(required);
        result.LinesCalculated.ShouldBe(required - excludedCount);
    }

    [Fact]
    public void Unavailable_StillExplainsEveryLine_AndNeverFlagsPlausibility()
    {
        var recipe = Recipe(4, null, Line(1, Oil(), Quantity.Unspecified), Line(2, Oil(), Quantity.ToTaste));

        var result = Calculate(recipe, Oil());

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        result.Lines.Count.ShouldBe(2);
        result.Lines.ShouldAllBe(l => l.Outcome == NutritionLineOutcome.Excluded);
        result.NeedsReview.ShouldBeFalse();
        result.TotalGrams.ShouldBe(0m);
    }

    // ---------------------------------------------------------------- worked example (e)

    [Fact]
    public void ExampleE_AKilogramOfFlourAndALitreOfOil_CountsTheOilPerServing_IsMedium_AndNeedsNoReview()
    {
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(1m, Unit.Kilogram)),
            Line(2, Oil(), Quantity.Of(1m, Unit.Litre)),
            Line(3, Egg(), Quantity.Of(1m, Unit.Piece)),
            Line(4, Salt(), Quantity.Of(1m, Unit.Pinch)));

        var result = Calculate(recipe, Flour(), Oil(), Egg(), Salt());

        // The litre of oil is frying fat: 4 servings x 25 ml x 0.92 = 92 g, not 920 g (version 3).
        // 3420 (flour) + 92 g * 9 = 828 (oil) + 78.375 (egg) = 4326.375; per serving 1081.59375.
        result.Total!.EnergyKcal.ShouldBe(4326.375m);
        result.PerServing!.EnergyKcal.ShouldBe(1081.594m);
        result.Status.ShouldBe(NutritionStatus.Medium); // the oil is an assumed amount
        result.Lines[1].Conversion!.Grams.ShouldBe(92m);
        result.Lines[1].Conversion!.Path.ShouldBe(ConversionPath.FryingOilPerServing);
        // Flour is 3420 / 4326.375 = 79.05 % of the energy: just under the 80 % dominant-line limit.
        result.NeedsReview.ShouldBeFalse();
        result.Plausibility.ShouldBeEmpty();
        result.Lines[3].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        result.Lines[3].Conversion!.Path.ShouldBe(ConversionPath.FixedPinch);
    }

    // ---------------------------------------------------------------- worked example (f)

    [Fact]
    public void ExampleF_ATonOfFlour_DoesNotFitTheStoredPrecision_Unavailable_OutOfRange()
    {
        var recipe = Recipe(4, null, Line(1, Flour(), Quantity.Of(1000m, Unit.Kilogram)));

        var result = Calculate(recipe, Flour());

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        result.Total.ShouldBeNull();
        result.PerServing.ShouldBeNull();
        var issue = result.Plausibility.ShouldHaveSingleItem();
        issue.Rule.ShouldBe(PlausibilityRule.OutOfRange);
        issue.Value.ShouldBe(3_420_000m);
        result.NeedsReview.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void BaseServingsBelowOne_IsUnavailable(int servings)
    {
        var result = Calculate(Recipe(servings, null, Line(1, Flour(), Quantity.Of(100m, Unit.Gram))), Flour());

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        result.Total.ShouldBeNull();
        result.Plausibility.ShouldBeEmpty();
    }

    [Fact]
    public void NoLines_OrOnlyOptionalLines_IsUnavailable()
    {
        Calculate(Recipe(4, null)).Status.ShouldBe(NutritionStatus.Unavailable);

        var optionalOnly = Recipe(4, null, Line(1, Flour(), Quantity.Of(100m, Unit.Gram), optional: true));
        var result = Calculate(optionalOnly, Flour());
        result.Status.ShouldBe(NutritionStatus.Unavailable);
        result.LinesTotal.ShouldBe(0);
    }

    [Fact]
    public void OnlyNegligibleLines_IsUnavailable_BecauseNothingWasCalculated()
    {
        var result = Calculate(Recipe(4, null, Line(1, Salt(), Quantity.ToTaste)), Salt());

        result.Status.ShouldBe(NutritionStatus.Unavailable);
    }

    // ---------------------------------------------------------------- the 10 % null-nutrient rule

    [Fact]
    public void ASmallLineWithAnUnknownNutrient_IsIgnored_ButCapsTheStatusAtMedium()
    {
        var spice = Product(6, Food(106, Per100(100m, 1m, 1m, 1m, 0m, null, 0m), "fineli"));
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(2m, Unit.TeaCup)),
            Line(2, Egg(), Quantity.Range(2m, 3m, Unit.Piece)),
            Line(3, spice, Quantity.Of(10m, Unit.Gram)));

        var result = Calculate(recipe, Flour(), Egg(), spice);

        result.Total!.SugarsG.ShouldBe(2.888m); // the spice adds nothing, the others add 2.8875
        result.Status.ShouldBe(NutritionStatus.Medium);
    }

    [Theory]
    [InlineData(10, false)] // 10 kcal of 100 is exactly 10 %: not above, so it is ignored
    [InlineData(11, true)] // 11 kcal of 101 is 10.9 %: the nutrient is null for the recipe
    public void TheTenPercentRule_IsStrictlyAbove(int grams, bool sugarsNull)
    {
        var big = Product(7, Food(107, Per100(90m, 1m, 1m, 1m, 0m, 5m, 0m), "fineli"));
        var small = Product(8, Food(108, Per100(100m, 1m, 1m, 1m, 0m, null, 0m), "fineli"));
        var recipe = Recipe(1, null, Line(1, big, Quantity.Of(100m, Unit.Gram)), Line(2, small, Quantity.Of(grams, Unit.Gram)));

        var result = Calculate(recipe, big, small);

        (result.Total!.SugarsG is null).ShouldBe(sugarsNull);
        if (!sugarsNull)
        {
            result.Total.SugarsG.ShouldBe(5m);
            result.Status.ShouldBe(NutritionStatus.Medium);
        }
    }

    [Fact]
    public void ANutrientNull_OnEveryLine_IsNullForTheRecipe()
    {
        var a = Product(7, Food(107, Per100(100m, 1m, 1m, 1m, 0m, null, 0m), "fineli"));

        var result = Calculate(Recipe(1, null, Line(1, a, Quantity.Of(100m, Unit.Gram))), a);

        result.Total!.SugarsG.ShouldBeNull();
        result.Total.EnergyKcal.ShouldBe(100m);
    }

    // ---------------------------------------------------------------- what keeps a recipe from High

    [Fact]
    public void ASuggestedMapping_CapsAtMedium()
    {
        var result = Calculate(WorkedExampleA(), Flour(NutritionMatchStatus.Suggested), Egg(), Salt());

        result.Status.ShouldBe(NutritionStatus.Medium);
        result.Total!.EnergyKcal.ShouldBe(948.338m);
    }

    [Fact]
    public void ASuggestedUnitWeight_CapsAtMedium()
    {
        var egg = Egg() with { UnitWeights = [new NutritionUnitWeightInput(Unit.Piece, 55m, UnitWeightSource.Admin, UnitWeightStatus.Suggested)] };

        var result = Calculate(WorkedExampleA(), Flour(), egg, Salt());

        result.Status.ShouldBe(NutritionStatus.Medium);
        result.Lines[1].Conversion!.Path.ShouldBe(ConversionPath.UnitWeight);
    }

    [Fact]
    public void ADefaultDensity_CapsAtMedium()
    {
        var recipe = Recipe(4, null, Line(1, Flour(), Quantity.Of(100m, Unit.Gram)), Line(2, Oil(DensitySource.Default), Quantity.Of(100m, Unit.Millilitre)));

        Calculate(recipe, Flour(), Oil(DensitySource.Default)).Status.ShouldBe(NutritionStatus.Medium);
        Calculate(recipe, Flour(), Oil(DensitySource.Admin)).Status.ShouldBe(NutritionStatus.High);
        Calculate(recipe, Flour(), Oil(null)).Status.ShouldBe(NutritionStatus.Medium);
    }

    [Theory]
    [InlineData(NutritionMatchStatus.Suggested)]
    [InlineData(NutritionMatchStatus.Unmatched)]
    public void ANegligibleLineWithoutAConfirmedProfile_CapsAtMedium(NutritionMatchStatus status)
    {
        var result = Calculate(WorkedExampleA(), Flour(), Egg(), Salt(status));

        result.Status.ShouldBe(NutritionStatus.Medium);
        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
    }

    [Fact]
    public void AnAdminTypicalPack_AndAConfirmedUnitWeight_AreHighGrade()
    {
        var beans = Product(9, Food(109, Per100(100m, 1m, 1m, 1m, 0m, 0m, 0m), "fineli"), pack: Quantity.Of(400m, Unit.Gram));
        var recipe = Recipe(4, null, Line(1, beans, Quantity.Of(1m, Unit.Can)), Line(2, Flour(), Quantity.Of(100m, Unit.Gram)));

        var result = Calculate(recipe, beans, Flour());

        result.Status.ShouldBe(NutritionStatus.High);
        result.Lines[0].Conversion!.Grams.ShouldBe(400m);
    }

    // ---------------------------------------------------------------- mapping exclusions

    private static (NutritionLineOutcome Outcome, NutritionExclusionReason? Reason) Classify(NutritionProductInput? product, Quantity quantity, bool inDictionary = true)
    {
        var filler = Flour();
        var id = product?.ProductId ?? Id(99);
        var recipe = Recipe(
            4,
            null,
            Line(1, filler, Quantity.Of(100m, Unit.Gram)),
            new NutritionLineInput(2, id, quantity, false));
        var products = inDictionary && product is not null ? ProductMap(filler, product) : ProductMap(filler);

        var line = NutritionCalculator.Calculate(recipe, products).Lines[1];
        return (line.Outcome, line.Reason);
    }

    private static NutritionProductInput Mapped(
        NutritionMatchStatus status = NutritionMatchStatus.Confirmed,
        bool dish = false,
        bool flagged = false,
        bool retired = false,
        decimal? kcal = 100m,
        bool negligible = false) =>
        Product(20, Food(120, Per100(kcal, 1m, 1m, 1m, 0m, 0m, 0m), "fineli", dish, flagged, retired), status, negligible);

    [Fact]
    public void MappingExclusion_NotMapped_ForAnUnmatchedProduct() =>
        Classify(Product(20, null, NutritionMatchStatus.Unmatched), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NotMapped));

    [Fact]
    public void MappingExclusion_NotMapped_ForAProductMissingFromTheBatch() =>
        Classify(Product(20, null), Quantity.Of(10m, Unit.Gram), inDictionary: false).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NotMapped));

    [Fact]
    public void MappingExclusion_NotMapped_ForASuggestedMappingWithoutAFood() =>
        Classify(Product(20, null, NutritionMatchStatus.Suggested), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NotMapped));

    [Fact]
    public void MappingExclusion_NoMatch() =>
        Classify(Product(20, Food(120, Per100(100m)), NutritionMatchStatus.NoMatch), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NoMatch));

    [Fact]
    public void MappingExclusion_FoodRetired() =>
        Classify(Mapped(retired: true), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.FoodRetired));

    [Fact]
    public void MappingExclusion_FoodEnergyFlagged() =>
        Classify(Mapped(flagged: true), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.FoodEnergyFlagged));

    [Fact]
    public void MappingExclusion_ADishWithASuggestedMapping() =>
        Classify(Mapped(NutritionMatchStatus.Suggested, dish: true), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.DishNotConfirmed));

    [Fact]
    public void MappingExclusion_AFoodWithoutEnergy() =>
        Classify(Mapped(kcal: null), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.FoodWithoutEnergy));

    [Fact]
    public void ADishWithAConfirmedMapping_IsCalculated() =>
        Classify(Mapped(dish: true), Quantity.Of(10m, Unit.Gram)).ShouldBe((NutritionLineOutcome.Calculated, (NutritionExclusionReason?)null));

    [Fact]
    public void MappingProblems_AreCheckedInOrder_RetiredFirst_ThenFlagged_ThenDish_ThenEnergy()
    {
        NutritionCalculator.MappingProblem(Mapped(NutritionMatchStatus.Suggested, dish: true, flagged: true, retired: true, kcal: null)).ShouldBe(NutritionExclusionReason.FoodRetired);
        NutritionCalculator.MappingProblem(Mapped(NutritionMatchStatus.Suggested, dish: true, flagged: true, kcal: null)).ShouldBe(NutritionExclusionReason.FoodEnergyFlagged);
        NutritionCalculator.MappingProblem(Mapped(NutritionMatchStatus.Suggested, dish: true, kcal: null)).ShouldBe(NutritionExclusionReason.DishNotConfirmed);
        NutritionCalculator.MappingProblem(Mapped(kcal: null)).ShouldBe(NutritionExclusionReason.FoodWithoutEnergy);
        NutritionCalculator.MappingProblem(Mapped()).ShouldBeNull();
    }

    [Fact]
    public void ConversionExclusions_NoDensity_NoUnitWeight_NoAmount()
    {
        Classify(Mapped(), Quantity.Of(1m, Unit.Millilitre)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NoDensity));
        Classify(Mapped(), Quantity.Of(1m, Unit.Piece)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NoUnitWeight));
        Classify(Mapped(), Quantity.Unspecified).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NoAmount));
    }

    [Fact]
    public void NoAmount_WinsOverAMappingProblem()
    {
        Classify(Product(20, null, NutritionMatchStatus.Unmatched), Quantity.ToTaste).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NoAmount));
    }

    [Fact]
    public void AMappingProblem_WinsOverAConversionProblem()
    {
        Classify(Product(20, null, NutritionMatchStatus.Unmatched), Quantity.Of(1m, Unit.Millilitre)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.NotMapped));
        Classify(Mapped(retired: true), Quantity.Of(1m, Unit.Piece)).ShouldBe((NutritionLineOutcome.Excluded, NutritionExclusionReason.FoodRetired));
    }

    [Theory]
    [InlineData(Unit.ToTaste)]
    [InlineData(Unit.Unspecified)]
    [InlineData(Unit.Millilitre)]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Gram)]
    public void ANegligibleProduct_ThatCannotBeCalculated_CostsNothing(Unit unit)
    {
        var salt = Product(20, null, NutritionMatchStatus.Confirmed, negligible: true);
        var quantity = unit is Unit.ToTaste or Unit.Unspecified ? new Quantity(null, null, unit) : Quantity.Of(2m, unit);

        var (outcome, reason) = Classify(salt, quantity);

        outcome.ShouldBe(NutritionLineOutcome.Negligible);
        reason.ShouldBeNull();
    }

    [Fact]
    public void ANegligibleProductWithAFoodAndAnAmount_IsStillCalculated()
    {
        var vinegar = Mapped(negligible: true);

        Classify(vinegar, Quantity.Of(10m, Unit.Gram)).Outcome.ShouldBe(NutritionLineOutcome.Calculated);
    }

    [Fact]
    public void OptionalLines_AreNeverCounted_EvenWhenTheyWouldCalculate()
    {
        var recipe = Recipe(
            4,
            null,
            Line(1, Flour(), Quantity.Of(100m, Unit.Gram)),
            Line(2, Egg(), Quantity.Of(10m, Unit.Piece), optional: true),
            Line(3, Product(20, null, NutritionMatchStatus.Unmatched), Quantity.ToTaste, optional: true));

        var result = Calculate(recipe, Flour(), Egg());

        result.Total!.EnergyKcal.ShouldBe(342m);
        result.LinesTotal.ShouldBe(1);
        result.Excluded.ShouldBeEmpty();
        result.OptionalExcluded.Select(l => l.Position).ShouldBe([2, 3]);
        result.Status.ShouldBe(NutritionStatus.High);
    }

    // ---------------------------------------------------------------- servings

    [Fact]
    public void PerServing_DoesNotDependOnTheServingsTheRecipeIsDisplayedAt()
    {
        // The same dish written for 4 and for 8 servings (every amount doubled) has the same values per serving.
        var four = Recipe(4, null, Line(1, Flour(), Quantity.Of(250m, Unit.Gram)), Line(2, Egg(), Quantity.Of(2m, Unit.Piece)));
        var eight = Recipe(8, null, Line(1, Flour(), Quantity.Of(500m, Unit.Gram)), Line(2, Egg(), Quantity.Of(4m, Unit.Piece)));

        var a = Calculate(four, Flour(), Egg());
        var b = Calculate(eight, Flour(), Egg());

        a.PerServing.ShouldBe(b.PerServing);
        b.Total!.EnergyKcal.ShouldBe(a.Total!.EnergyKcal * 2);
        a.BaseServings.ShouldBe(4);
        b.BaseServings.ShouldBe(8);
    }

    // ---------------------------------------------------------------- plausibility

    [Theory]
    [InlineData(14.9, true)]
    [InlineData(15, false)]
    public void Plausibility_EnergyPerServing_Lower(double grams, bool flagged)
    {
        var food = Product(30, Food(130, Per100(100m, 1m, 1m, 1m, 0m, 0m, 0m), "fineli"));

        var result = Calculate(Recipe(1, null, Line(1, food, Quantity.Of((decimal)grams, Unit.Gram))), food);

        result.NeedsReview.ShouldBe(flagged);
        if (flagged)
        {
            var issue = result.Plausibility.ShouldHaveSingleItem();
            issue.Rule.ShouldBe(PlausibilityRule.EnergyPerServing);
            issue.Value.ShouldBe(14.9m);
            result.Status.ShouldNotBe(NutritionStatus.Unavailable);
        }
    }

    [Theory]
    [InlineData(2500, false)]
    [InlineData(2501, true)]
    public void Plausibility_EnergyPerServing_Upper(int grams, bool flagged)
    {
        var food = Product(30, Food(130, Per100(100m, 1m, 1m, 1m, 0m, 0m, 0m), "fineli"));

        var result = Calculate(Recipe(1, null, Line(1, food, Quantity.Of(grams, Unit.Gram))), food);

        result.NeedsReview.ShouldBe(flagged);
        result.Plausibility.Any(i => i.Rule == PlausibilityRule.EnergyPerServing).ShouldBe(flagged);
    }

    [Theory]
    [InlineData(900, false)]
    [InlineData(950, true)]
    public void Plausibility_EnergyDensity_Over900KcalPer100GOfIngredients(int kcalPer100G, bool flagged)
    {
        var food = Product(30, Food(130, Per100(kcalPer100G, 1m, 1m, 100m, 0m, 0m, 0m), "fineli"));

        var result = Calculate(Recipe(1, null, Line(1, food, Quantity.Of(100m, Unit.Gram))), food);

        result.Plausibility.Any(i => i.Rule == PlausibilityRule.EnergyDensity).ShouldBe(flagged);
        if (flagged)
        {
            result.Plausibility.Single(i => i.Rule == PlausibilityRule.EnergyDensity).Value.ShouldBe(950m);
        }
    }

    [Fact]
    public void Plausibility_ASingleLineRecipe_IsNotFlaggedAsDominant_EvenForAFat()
    {
        var result = Calculate(Recipe(1, null, Line(1, Oil(), Quantity.Of(100m, Unit.Gram))), Oil());

        result.Plausibility.ShouldBeEmpty();
        result.NeedsReview.ShouldBeFalse();
    }

    [Fact]
    public void Plausibility_ADominantLine_ThatIsNotTheHeaviest_IsFlagged()
    {
        var vegetable = Generic(31, 5m);
        var recipe = Recipe(1, null, Line(1, Oil(), Quantity.Of(60m, Unit.Gram)), Line(2, vegetable, Quantity.Of(900m, Unit.Gram)));

        var result = Calculate(recipe, Oil(), vegetable);

        var issue = result.Plausibility.ShouldHaveSingleItem();
        issue.Rule.ShouldBe(PlausibilityRule.DominantLine);
        issue.Position.ShouldBe(1);
        issue.Value.ShouldBe(0.9231m); // 540 of 585 kcal
        result.NeedsReview.ShouldBeTrue();
    }

    [Fact]
    public void Plausibility_AFatThatIsTheHeaviestLine_IsStillFlagged_WhenOtherLinesExist()
    {
        var pinch = Generic(31, 20m);
        var recipe = Recipe(4, null, Line(1, Oil(), Quantity.Of(400m, Unit.Gram)), Line(2, pinch, Quantity.Of(20m, Unit.Gram)));

        var result = Calculate(recipe, Oil(), pinch);

        var issue = result.Plausibility.ShouldHaveSingleItem();
        issue.Rule.ShouldBe(PlausibilityRule.DominantLine);
        issue.Position.ShouldBe(1);
        issue.Value.ShouldBe(0.9989m);
    }

    [Fact]
    public void Plausibility_ADominantMainLineThatIsNotAFat_IsNotFlagged()
    {
        var carrot = Generic(31, 41m);
        var recipe = Recipe(2, null, Line(1, Flour(), Quantity.Of(400m, Unit.Gram)), Line(2, carrot, Quantity.Of(10m, Unit.Gram)));

        var result = Calculate(recipe, Flour(), carrot);

        result.Plausibility.ShouldBeEmpty();
        result.NeedsReview.ShouldBeFalse();
    }

    [Fact]
    public void Plausibility_TwoIssues_CanFireTogether()
    {
        // 100 g of a 950 kcal food in a 1 serving recipe next to 1 g of something: density and a dominant fat.
        var rich = Product(30, Food(130, Per100(950m, 1m, 1m, 100m, 0m, 0m, 0m), "fineli"));
        var other = Generic(31, 10m);
        var recipe = Recipe(1, null, Line(1, rich, Quantity.Of(100m, Unit.Gram)), Line(2, other, Quantity.Of(1m, Unit.Gram)));

        var result = Calculate(recipe, rich, other);

        result.Plausibility.Select(i => i.Rule).ShouldBe([PlausibilityRule.EnergyDensity, PlausibilityRule.DominantLine]);
    }

    [Theory]
    [InlineData(1, 1000.0, false)] // exactly 500 kcal per serving: exempt
    [InlineData(1, 1000.002, true)] // 500.0001: the unrounded value is compared
    [InlineData(1, 999.0, false)]
    [InlineData(2, 2000.0, false)] // 1,000 kcal in 2 servings: the limit is per serving
    [InlineData(2, 2000.004, true)]
    public void Plausibility_DominantLine_AppliesOnlyAbove500KcalPerServing(int servings, double vegetableGrams, bool flagged)
    {
        var vegetable = Generic(31, 5m);
        var recipe = Recipe(
            servings,
            null,
            Line(1, Oil(), Quantity.Of(50m * servings, Unit.Gram)),
            Line(2, vegetable, Quantity.Of((decimal)vegetableGrams, Unit.Gram)));

        var result = Calculate(recipe, Oil(), vegetable);

        result.NeedsReview.ShouldBe(flagged);
        result.Plausibility.Select(i => i.Rule).ShouldBe(flagged ? [PlausibilityRule.DominantLine] : []);
        result.ReviewRules.ShouldBe(flagged ? RecipeReviewRules.DominantLine : RecipeReviewRules.None);
    }

    [Fact]
    public void Plausibility_AtOrBelow500Kcal_TheEnergyDensityRule_StillFires()
    {
        // 190 kcal per serving, 950 kcal per 100 g of ingredients; the dominant fat is exempt.
        var rich = Product(30, Food(130, Per100(950m, 1m, 1m, 100m, 0m, 0m, 0m), "fineli"));
        var other = Generic(31, 10m);
        var recipe = Recipe(1, null, Line(1, rich, Quantity.Of(20m, Unit.Gram)), Line(2, other, Quantity.Of(0.1m, Unit.Gram)));

        var result = Calculate(recipe, rich, other);

        result.Plausibility.ShouldHaveSingleItem().Rule.ShouldBe(PlausibilityRule.EnergyDensity);
    }

    [Fact]
    public void Plausibility_AtOrBelow500Kcal_TheEnergyPerServingRule_StillFires()
    {
        var vegetable = Generic(31, 5m);
        var recipe = Recipe(1, null, Line(1, Oil(), Quantity.Of(1m, Unit.Gram)), Line(2, vegetable, Quantity.Of(10m, Unit.Gram)));

        var result = Calculate(recipe, Oil(), vegetable);

        result.Plausibility.ShouldHaveSingleItem().Rule.ShouldBe(PlausibilityRule.EnergyPerServing);
    }

    // ---------------------------------------------------------------- attribution

    [Fact]
    public void SourceCodes_AreDistinctAndSorted()
    {
        var a = Generic(40, 100m, "usda-sr");
        var b = Generic(41, 100m, "fineli");
        var c = Generic(42, 100m, "fineli");
        var d = Generic(43, 100m, "ncpha");
        var recipe = Recipe(
            4,
            null,
            Line(1, a, Quantity.Of(100m, Unit.Gram)),
            Line(2, b, Quantity.Of(100m, Unit.Gram)),
            Line(3, c, Quantity.Of(100m, Unit.Gram)),
            Line(4, d, Quantity.Of(100m, Unit.Gram)));

        Calculate(recipe, a, b, c, d).SourceCodes.ShouldBe(["fineli", "ncpha", "usda-sr"]);
    }

    [Fact]
    public void SourceCodes_LeaveOutFoodsThatWereNotUsed()
    {
        var used = Generic(40, 100m, "fineli");
        var retired = Product(41, Food(141, Per100(100m), "usda-sr", false, false, true));
        var recipe = Recipe(4, null, Line(1, used, Quantity.Of(100m, Unit.Gram)), Line(2, retired, Quantity.Of(100m, Unit.Gram)));

        Calculate(recipe, used, retired).SourceCodes.ShouldBe(["fineli"]);
    }

    [Fact]
    public void Calculate_IsDeterministic()
    {
        var a = Calculate(WorkedExampleA(500), Flour(), Egg(), Salt());
        var b = Calculate(WorkedExampleA(500), Flour(), Egg(), Salt());

        a.Total.ShouldBe(b.Total);
        a.PerServing.ShouldBe(b.PerServing);
        a.InputHash.ShouldBe(b.InputHash);
    }
}
