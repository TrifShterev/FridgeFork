using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>Unit to grams conversion (nutrition plan section 5.2): factors, precedence, quality, and what never converts.</summary>
public sealed class UnitToGramsTests
{
    private static NutritionProductInput Water => Product(10, null, density: 1m, densitySource: DensitySource.Admin);

    // ---------------------------------------------------------------- mass and volume factors

    [Theory]
    [InlineData(Unit.Gram, 1)]
    [InlineData(Unit.Kilogram, 1000)]
    public void Mass_UsesFixedFactors_WithoutAProduct(Unit unit, int factor)
    {
        var result = UnitToGrams.Convert(Quantity.Of(2m, unit), null);

        result.Grams.ShouldBe(2m * factor);
        result.Path.ShouldBe(ConversionPath.Mass);
        result.Quality.ShouldBe(ConversionQuality.Exact);
        result.Failure.ShouldBeNull();
        result.IsHighGrade.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Unit.Millilitre, "1")]
    [InlineData(Unit.Litre, "1000")]
    [InlineData(Unit.Teaspoon, "5")]
    [InlineData(Unit.Tablespoon, "15")]
    [InlineData(Unit.CoffeeSpoon, "2.5")]
    [InlineData(Unit.TeaCup, "200")]
    [InlineData(Unit.CoffeeCup, "100")]
    [InlineData(Unit.Glass, "250")]
    [InlineData(Unit.Drop, "0.05")]
    public void Volume_MillilitresPerUnit_AreTheDocumentedSizes(Unit unit, string expectedMl)
    {
        var ml = decimal.Parse(expectedMl, System.Globalization.CultureInfo.InvariantCulture);

        UnitToGrams.MillilitresPer(unit).ShouldBe(ml);
        // Density 1 g/ml: grams equal millilitres. Two units of each.
        UnitToGrams.Convert(Quantity.Of(2m, unit), Water).Grams.ShouldBe(2m * ml);
    }

    [Theory]
    [InlineData(Unit.Gram)]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Pinch)]
    [InlineData(Unit.Clove)]
    [InlineData(Unit.Packet)]
    [InlineData(Unit.Unspecified)]
    public void MillilitresPer_IsNull_ForNonVolumeUnits(Unit unit) => UnitToGrams.MillilitresPer(unit).ShouldBeNull();

    [Fact]
    public void Volume_WithDensity_MultipliesMillilitres()
    {
        var oil = Product(11, null, density: 0.92m, densitySource: DensitySource.Portion);

        UnitToGrams.Convert(Quantity.Of(1m, Unit.Litre), oil).Grams.ShouldBe(920m);
    }

    // ---------------------------------------------------------------- ranges and no amount

    [Fact]
    public void Range_UsesTheMidpoint()
    {
        UnitToGrams.Convert(Quantity.Range(2m, 3m, Unit.Gram), null).Grams.ShouldBe(2.5m);
        UnitToGrams.Convert(Quantity.Range(1m, 2m, Unit.Kilogram), null).Grams.ShouldBe(1500m);
        UnitToGrams.Midpoint(Quantity.Range(2m, 3m, Unit.Piece)).ShouldBe(2.5m);
        UnitToGrams.Midpoint(Quantity.Of(4m, Unit.Piece)).ShouldBe(4m);
        UnitToGrams.Midpoint(Quantity.ToTaste).ShouldBeNull();
    }

    [Theory]
    [InlineData(Unit.Unspecified)]
    [InlineData(Unit.ToTaste)]
    public void NoAmountUnits_FailWithNoAmount_AndNullGrams(Unit unit)
    {
        var result = UnitToGrams.Convert(new Quantity(5m, null, unit), Water);

        result.Succeeded.ShouldBeFalse();
        result.Grams.ShouldBeNull();
        result.Failure.ShouldBe(ConversionFailure.NoAmount);
        result.Path.ShouldBeNull();
        result.Quality.ShouldBeNull();
    }

    [Theory]
    [InlineData(Unit.Gram)]
    [InlineData(Unit.Tablespoon)]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Pinch)]
    public void ANullAmount_FailsWithNoAmount(Unit unit)
    {
        var result = UnitToGrams.Convert(new Quantity(null, null, unit), Water);

        result.Grams.ShouldBeNull();
        result.Failure.ShouldBe(ConversionFailure.NoAmount);
    }

    // ---------------------------------------------------------------- failures

    [Theory]
    [InlineData(Unit.Millilitre)]
    [InlineData(Unit.Tablespoon)]
    [InlineData(Unit.TeaCup)]
    public void Volume_WithoutDensityOrPortion_FailsWithNoDensity_NeverOneGramPerMl(Unit unit)
    {
        UnitToGrams.Convert(Quantity.Of(1m, unit), null).Failure.ShouldBe(ConversionFailure.NoDensity);
        UnitToGrams.Convert(Quantity.Of(1m, unit), NutritionProductInput.Unprofiled(Id(5))).Grams.ShouldBeNull();
    }

    [Theory]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Clove)]
    [InlineData(Unit.Head)]
    [InlineData(Unit.Bunch)]
    [InlineData(Unit.Handful)]
    [InlineData(Unit.Slice)]
    [InlineData(Unit.Cube)]
    [InlineData(Unit.Packet)]
    public void Countable_WithoutAnyWeight_FailsWithNoUnitWeight(Unit unit)
    {
        var result = UnitToGrams.Convert(Quantity.Of(2m, unit), NutritionProductInput.Unprofiled(Id(5)));

        result.Grams.ShouldBeNull();
        result.Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    // ---------------------------------------------------------------- unit weights

    [Fact]
    public void AnExactUnitProductWeight_WinsOverDensityAndPortions()
    {
        var weights = new NutritionUnitWeightInput(Unit.Tablespoon, 12m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed);
        var product = Product(12, Food(110, Per100(100m), "fineli", false, false, false, Rkl(10m)), density: 1m, densitySource: DensitySource.Admin, pack: null, weights: [weights]);

        var result = UnitToGrams.Convert(Quantity.Of(2m, Unit.Tablespoon), product);

        result.Grams.ShouldBe(24m);
        result.Path.ShouldBe(ConversionPath.UnitWeight);
        result.Quality.ShouldBe(ConversionQuality.Admin);
    }

    [Fact]
    public void AUnitWeightOfAnotherUnit_IsNotUsed()
    {
        var weights = new NutritionUnitWeightInput(Unit.Teaspoon, 4m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed);
        var product = Product(12, null, density: 0.5m, densitySource: DensitySource.Admin, pack: null, weights: [weights]);

        var result = UnitToGrams.Convert(Quantity.Of(1m, Unit.Tablespoon), product);

        result.Path.ShouldBe(ConversionPath.ProfileDensity);
        result.Grams.ShouldBe(7.5m);
    }

    [Fact]
    public void ConfirmedUnitWeight_BeatsASuggestedOne()
    {
        var product = Product(
            12,
            null,
            pack: null,
            weights:
            [
                new NutritionUnitWeightInput(Unit.Clove, 9m, UnitWeightSource.Admin, UnitWeightStatus.Suggested),
                new NutritionUnitWeightInput(Unit.Clove, 4m, UnitWeightSource.Portion, UnitWeightStatus.Confirmed),
            ]);

        UnitToGrams.Convert(Quantity.Of(3m, Unit.Clove), product).Grams.ShouldBe(12m);
    }

    [Theory]
    [InlineData(UnitWeightStatus.Suggested, UnitWeightSource.Admin, ConversionQuality.Suggested, false)]
    [InlineData(UnitWeightStatus.Suggested, UnitWeightSource.Portion, ConversionQuality.Suggested, false)]
    [InlineData(UnitWeightStatus.Confirmed, UnitWeightSource.Admin, ConversionQuality.Admin, true)]
    [InlineData(UnitWeightStatus.Confirmed, UnitWeightSource.Portion, ConversionQuality.Source, true)]
    [InlineData(UnitWeightStatus.Confirmed, UnitWeightSource.TypicalPack, ConversionQuality.Source, true)]
    public void UnitWeight_QualityMapping(UnitWeightStatus status, UnitWeightSource source, ConversionQuality quality, bool highGrade)
    {
        var product = Product(12, null, pack: null, weights: [new NutritionUnitWeightInput(Unit.Clove, 4m, source, status)]);

        var result = UnitToGrams.Convert(Quantity.Of(1m, Unit.Clove), product);

        result.Quality.ShouldBe(quality);
        result.IsHighGrade.ShouldBe(highGrade);
    }

    [Fact]
    public void UnitWeights_OfZeroOrLess_AreIgnored()
    {
        var product = Product(
            12,
            null,
            density: 2m,
            densitySource: DensitySource.Admin,
            pack: null,
            weights:
            [
                new NutritionUnitWeightInput(Unit.Millilitre, 0m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed),
                new NutritionUnitWeightInput(Unit.Clove, -3m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed),
            ]);

        UnitToGrams.Convert(Quantity.Of(10m, Unit.Millilitre), product).Grams.ShouldBe(20m);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Clove), product).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    // ---------------------------------------------------------------- spoons and density

    [Fact]
    public void Tablespoon_UsesTheFoodsSpoonPortion_BeforeDensity()
    {
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Dl(55m), Rkl(10m)), density: 0.9m, densitySource: DensitySource.Admin);

        var result = UnitToGrams.Convert(Quantity.Of(2m, Unit.Tablespoon), product);

        result.Grams.ShouldBe(20m);
        result.Path.ShouldBe(ConversionPath.SpoonPortion);
        result.Quality.ShouldBe(ConversionQuality.Source);
    }

    [Fact]
    public void Teaspoon_UsesTheFoodsSpoonPortion_ScaledByItsAmount()
    {
        var spoons = new NutritionPortionInput("TL2", Unit.Teaspoon, 2m, 9m, 10m);
        var product = Product(13, Food(111, Per100(100m), "usda-sr", false, false, false, spoons));

        var result = UnitToGrams.Convert(Quantity.Of(3m, Unit.Teaspoon), product);

        result.Grams.ShouldBe(13.5m);
        result.Path.ShouldBe(ConversionPath.SpoonPortion);
    }

    [Fact]
    public void Tablespoon_WithoutASpoonPortion_FallsBackToDensity()
    {
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Dl(55m)));

        var result = UnitToGrams.Convert(Quantity.Of(2m, Unit.Tablespoon), product);

        result.Path.ShouldBe(ConversionPath.PortionDensity);
        result.Grams.ShouldBe(16.5m);
    }

    [Fact]
    public void OtherVolumes_NeverUseTheSpoonPortion()
    {
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Rkl(10m)));

        // The tablespoon portion is the only volume portion, so it still gives a density (10 g / 15 ml), but through the portion-density path.
        var result = UnitToGrams.Convert(Quantity.Of(30m, Unit.Millilitre), product);

        result.Path.ShouldBe(ConversionPath.PortionDensity);
        result.Grams.ShouldBe(20m);
    }

    [Fact]
    public void ProfileDensity_BeatsPortionDensity()
    {
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Dl(55m)), density: 0.5m, densitySource: DensitySource.Admin);

        var result = UnitToGrams.Convert(Quantity.Of(100m, Unit.Millilitre), product);

        result.Grams.ShouldBe(50m);
        result.Path.ShouldBe(ConversionPath.ProfileDensity);
    }

    [Fact]
    public void PortionDensity_UsesTheLargestVolumePortionFirst()
    {
        // DL (100 ml, 55 g = 0.55) is larger than RKL (15 ml, 10 g = 0.667) and TL (5 ml, 4 g = 0.8).
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Tl(4m), Rkl(10m), Dl(55m)));

        var result = UnitToGrams.Convert(Quantity.Of(200m, Unit.Millilitre), product);

        result.Grams.ShouldBe(110m);
        result.Path.ShouldBe(ConversionPath.PortionDensity);
        result.Quality.ShouldBe(ConversionQuality.Source);
    }

    [Fact]
    public void ZeroOrNegativePortions_AreIgnored()
    {
        var product = Product(
            13,
            Food(
                111,
                Per100(100m),
                "fineli",
                false,
                false,
                false,
                new NutritionPortionInput("DL", Unit.Millilitre, 100m, 0m, 100m),
                new NutritionPortionInput("BAD", Unit.Millilitre, 1m, 5m, 0m),
                new NutritionPortionInput("NEG", Unit.Millilitre, 1m, -5m, 10m),
                new NutritionPortionInput("TL", Unit.Teaspoon, 1m, 0m, 5m),
                new NutritionPortionInput("KPL_M", Unit.Piece, 1m, 0m, null)));

        UnitToGrams.Convert(Quantity.Of(10m, Unit.Millilitre), product).Failure.ShouldBe(ConversionFailure.NoDensity);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Teaspoon), product).Failure.ShouldBe(ConversionFailure.NoDensity);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Piece), product).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    [Fact]
    public void ADensityOfZeroOrLess_IsIgnored()
    {
        var product = Product(13, Food(111, Per100(100m), "fineli", false, false, false, Dl(55m)), density: 0m, densitySource: DensitySource.Admin);

        UnitToGrams.Convert(Quantity.Of(100m, Unit.Millilitre), product).Path.ShouldBe(ConversionPath.PortionDensity);
        UnitToGrams.Convert(Quantity.Of(100m, Unit.Millilitre), Product(14, null, density: -1m, densitySource: DensitySource.Admin)).Failure.ShouldBe(ConversionFailure.NoDensity);
    }

    [Theory]
    [InlineData(DensitySource.Portion, ConversionQuality.Source, true)]
    [InlineData(DensitySource.Admin, ConversionQuality.Admin, true)]
    [InlineData(DensitySource.Default, ConversionQuality.Default, false)]
    [InlineData(null, ConversionQuality.Suggested, false)]
    public void ProfileDensity_QualityMapping(DensitySource? source, ConversionQuality quality, bool highGrade)
    {
        var result = UnitToGrams.Convert(Quantity.Of(100m, Unit.Millilitre), Product(14, null, density: 1m, densitySource: source));

        result.Quality.ShouldBe(quality);
        result.IsHighGrade.ShouldBe(highGrade);
    }

    // ---------------------------------------------------------------- pieces

    [Fact]
    public void Piece_PrefersKplM_ThenKplValm_ThenTheMeanOfTheOthers()
    {
        NutritionProductInput WithPieces(params NutritionPortionInput[] portions) => Product(15, Food(112, Per100(100m), "fineli", false, false, false, portions));

        var all = WithPieces(PieceOf("KPL_S", 40m), PieceOf("KPL_VALM", 52m), PieceOf("KPL_M", 60m), PieceOf("KPL_L", 80m));
        var noMedium = WithPieces(PieceOf("KPL_S", 40m), PieceOf("KPL_VALM", 52m), PieceOf("KPL_L", 80m));
        var others = WithPieces(PieceOf("KPL_S", 40m), PieceOf("KPL_L", 60m));

        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), all).Grams.ShouldBe(120m);
        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), noMedium).Grams.ShouldBe(104m);
        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), others).Grams.ShouldBe(100m);
        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), all).Path.ShouldBe(ConversionPath.PiecePortion);
        UnitToGrams.Convert(Quantity.Of(2m, Unit.Piece), all).Quality.ShouldBe(ConversionQuality.Source);
    }

    [Fact]
    public void Piece_PortionWithAnAmount_IsDividedByIt()
    {
        var product = Product(15, Food(112, Per100(100m), "usda-sr", false, false, false, PieceOf("large", 100m, 2m)));

        UnitToGrams.Convert(Quantity.Of(3m, Unit.Piece), product).Grams.ShouldBe(150m);
    }

    [Fact]
    public void PiecePortions_AreNotUsedForOtherCountableUnits()
    {
        var product = Product(15, Food(112, Per100(100m), "fineli", false, false, false, PieceOf("KPL_M", 60m)));

        UnitToGrams.Convert(Quantity.Of(1m, Unit.Clove), product).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Slice), product).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    [Fact]
    public void PieceUnitWeight_BeatsThePiecePortion()
    {
        var product = Product(
            15,
            Food(112, Per100(100m), "fineli", false, false, false, PieceOf("KPL_M", 60m)),
            pack: null,
            weights: [new NutritionUnitWeightInput(Unit.Piece, 70m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)]);

        var result = UnitToGrams.Convert(Quantity.Of(1m, Unit.Piece), product);

        result.Grams.ShouldBe(70m);
        result.Path.ShouldBe(ConversionPath.UnitWeight);
    }

    // ---------------------------------------------------------------- typical pack

    [Theory]
    [InlineData(Unit.Packet)]
    [InlineData(Unit.Can)]
    [InlineData(Unit.Jar)]
    [InlineData(Unit.Bottle)]
    public void TypicalPack_AppliesToPackagingUnits(Unit unit)
    {
        var product = Product(16, null, pack: Quantity.Of(400m, Unit.Gram));

        var result = UnitToGrams.Convert(Quantity.Of(2m, unit), product);

        result.Grams.ShouldBe(800m);
        result.Path.ShouldBe(ConversionPath.TypicalPack);
        result.Quality.ShouldBe(ConversionQuality.Admin);
        result.IsHighGrade.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Cube)]
    [InlineData(Unit.Slice)]
    [InlineData(Unit.Clove)]
    [InlineData(Unit.Bunch)]
    [InlineData(Unit.Handful)]
    public void TypicalPack_IsNotUsedForOtherCountables(Unit unit)
    {
        var product = Product(16, null, pack: Quantity.Of(400m, Unit.Gram));

        UnitToGrams.Convert(Quantity.Of(1m, unit), product).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    [Fact]
    public void TypicalPack_OnlyWhenItIsAMass()
    {
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), Product(16, null, pack: Quantity.Of(1m, Unit.Kilogram))).Grams.ShouldBe(1000m);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), Product(16, null, pack: Quantity.Of(500m, Unit.Millilitre))).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), Product(16, null, pack: Quantity.Of(2m, Unit.Piece))).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), Product(16, null, pack: Quantity.Of(0m, Unit.Gram))).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
        UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), Product(16, null, pack: null)).Failure.ShouldBe(ConversionFailure.NoUnitWeight);
    }

    [Fact]
    public void TypicalPack_RangeUsesTheMidpoint()
    {
        var product = Product(16, null, pack: Quantity.Range(400m, 600m, Unit.Gram));

        UnitToGrams.Convert(Quantity.Of(1m, Unit.Jar), product).Grams.ShouldBe(500m);
    }

    [Fact]
    public void ProductUnitWeight_BeatsTheTypicalPack()
    {
        var product = Product(
            16,
            null,
            pack: Quantity.Of(400m, Unit.Gram),
            weights: [new NutritionUnitWeightInput(Unit.Can, 250m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)]);

        var result = UnitToGrams.Convert(Quantity.Of(1m, Unit.Can), product);

        result.Grams.ShouldBe(250m);
        result.Path.ShouldBe(ConversionPath.UnitWeight);
    }

    // ---------------------------------------------------------------- pinch

    [Fact]
    public void Pinch_IsFortyCentigrams_WithoutAUnitWeight()
    {
        UnitToGrams.PinchGrams.ShouldBe(0.4m);

        var result = UnitToGrams.Convert(Quantity.Of(2m, Unit.Pinch), null);

        result.Grams.ShouldBe(0.8m);
        result.Path.ShouldBe(ConversionPath.FixedPinch);
        result.Quality.ShouldBe(ConversionQuality.Exact);
    }

    [Fact]
    public void Pinch_UsesTheProductsOwnPinchWeight()
    {
        var product = Product(17, null, pack: null, weights: [new NutritionUnitWeightInput(Unit.Pinch, 0.25m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)]);

        var result = UnitToGrams.Convert(Quantity.Of(2m, Unit.Pinch), product);

        result.Grams.ShouldBe(0.5m);
        result.Path.ShouldBe(ConversionPath.UnitWeight);
    }

    // ---------------------------------------------------------------- family

    [Theory]
    [InlineData(Unit.Unspecified, UnitFamily.NoAmount)]
    [InlineData(Unit.ToTaste, UnitFamily.NoAmount)]
    [InlineData(Unit.Gram, UnitFamily.Mass)]
    [InlineData(Unit.Kilogram, UnitFamily.Mass)]
    [InlineData(Unit.Glass, UnitFamily.Volume)]
    [InlineData(Unit.Drop, UnitFamily.Volume)]
    [InlineData(Unit.Pinch, UnitFamily.Pinch)]
    [InlineData(Unit.Piece, UnitFamily.Countable)]
    [InlineData(Unit.Bottle, UnitFamily.Countable)]
    public void FamilyOf_GroupsTheUnits(Unit unit, UnitFamily family) => UnitToGrams.FamilyOf(unit).ShouldBe(family);

    [Fact]
    public void EveryUnitValue_IsClassified_AndVolumeUnitsHaveAMillilitreSize()
    {
        foreach (var unit in Enum.GetValues<Unit>())
        {
            var family = UnitToGrams.FamilyOf(unit);
            (UnitToGrams.MillilitresPer(unit) is not null).ShouldBe(family == UnitFamily.Volume, $"{unit}");
        }
    }
}
