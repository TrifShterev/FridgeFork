using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// The estimated final weight (final-weight plan, phase E1): when there is one, the ingredient method (Σ grams × factor),
/// the dish method (all grams × dish factor), the exclusions, the plausibility bounds and the guarantee that nothing
/// changes without a table and a dish type.
/// </summary>
public sealed class NutritionEstimatedWeightTests
{
    /// <summary>
    /// The factors the tests rely on, as in cooking-yields.json (the committed file itself is checked by
    /// <see cref="CookingYieldTableTests"/>).
    /// </summary>
    private static readonly CookingYieldTable Table = new(
        [
            new IngredientYieldFactor(YieldGroup.NoChange, CookingMethod.Any, 1.00m),
            new IngredientYieldFactor(YieldGroup.RedMeat, CookingMethod.Oven, 0.72m),
            new IngredientYieldFactor(YieldGroup.Mushrooms, CookingMethod.Oven, 0.82m),
            new IngredientYieldFactor(YieldGroup.Vegetables, CookingMethod.Oven, 0.83m),
            new IngredientYieldFactor(YieldGroup.Rice, CookingMethod.Cooked, 2.94m),
            new IngredientYieldFactor(YieldGroup.Fish, CookingMethod.Steam, 0.80m),
            new IngredientYieldFactor(YieldGroup.Eggs, CookingMethod.Boil, 0.98m),
        ],
        [
            new DishYieldFactor(DishType.Bread, 0.90m),
            new DishYieldFactor(DishType.NoCook, 1.00m),
            new DishYieldFactor(DishType.RicePudding, 1.50m),
        ]);

    private static NutritionProductInput Item(
        int id,
        YieldGroup? group,
        decimal kcal = 100m,
        NutritionMatchStatus status = NutritionMatchStatus.Confirmed) =>
        Product(id, Food(1000 + id, Per100(kcal)), status) with { YieldGroup = group };

    /// <summary>Water-like product: negligible, no food, so its line is Negligible but may still convert to grams.</summary>
    private static NutritionProductInput Water(int id, YieldGroup? group = YieldGroup.CookingLiquid) =>
        Product(id, null, negligible: true) with { YieldGroup = group };

    private static NutritionProductInput Flr(int id = 20) => Item(id, YieldGroup.NoChange, 342m);

    private static Quantity G(decimal grams) => Quantity.Of(grams, Unit.Gram);

    private static (NutritionRecipeInput Recipe, NutritionProductInput[] Products) Build(
        DishType? dishType,
        params (NutritionProductInput Product, Quantity Quantity)[] lines)
    {
        var recipe = Recipe(4, null, [.. lines.Select((l, i) => Line(i + 1, l.Product, l.Quantity))]) with { DishType = dishType };
        return (recipe, [.. lines.Select(l => l.Product).DistinctBy(p => p.ProductId)]);
    }

    private static NutritionResult Run(DishType? dishType, params (NutritionProductInput Product, Quantity Quantity)[] lines) =>
        RunWith(Table, dishType, lines);

    private static NutritionResult RunWith(
        CookingYieldTable? table,
        DishType? dishType,
        params (NutritionProductInput Product, Quantity Quantity)[] lines)
    {
        var (recipe, products) = Build(dishType, lines);
        return NutritionCalculator.Calculate(recipe, ProductMap(products), table);
    }

    private static void ShouldHaveNoEstimate(NutritionResult result)
    {
        result.EstimatedFinalWeightGrams.ShouldBeNull();
        result.Per100G.ShouldBeNull();
        result.Per100GSource.ShouldBeNull();
        result.EstimateSkipReason.ShouldNotBeNull();
    }

    private static void ShouldBeEstimated(NutritionResult result, decimal grams)
    {
        result.EstimatedFinalWeightGrams.ShouldBe(grams);
        result.Per100G.ShouldNotBeNull();
        result.Per100GSource.ShouldBe(Per100GSource.Estimated);
        result.EstimateSkipReason.ShouldBeNull();
    }

    /// <summary>A valid Oven recipe: 500 g red meat and 200 g vegetables, estimate 360 + 166 = 526 g.</summary>
    private static (NutritionProductInput, Quantity)[] Roast() =>
    [
        (Item(1, YieldGroup.RedMeat, 250m), G(500m)),
        (Item(2, YieldGroup.Vegetables, 40m), G(200m)),
    ];

    // ---------------------------------------------------------------- no-op without a table or a dish type

    public static TheoryData<string> NoOpRecipes => new() { "high", "entered", "medium", "low", "unavailable" };

    private static (NutritionRecipeInput Recipe, Dictionary<Guid, NutritionProductInput> Products) NoOpCase(string name)
    {
        var flour = Flour() with { YieldGroup = YieldGroup.NoChange };
        var egg = Egg() with { YieldGroup = YieldGroup.Eggs };
        var salt = Salt();
        var unmapped = Product(7, null, NutritionMatchStatus.Unmatched);
        var lines = new List<NutritionLineInput>
        {
            Line(1, flour, Quantity.Of(2m, Unit.TeaCup)),
            Line(2, egg, Quantity.Range(2m, 3m, Unit.Piece)),
            Line(3, salt, Quantity.ToTaste),
            Line(4, flour, Quantity.Of(2m, Unit.Tablespoon), optional: true),
        };
        switch (name)
        {
            case "medium":
                egg = Egg(NutritionMatchStatus.Suggested) with { YieldGroup = YieldGroup.Eggs };
                break;
            case "low":
                lines.Add(Line(5, flour, G(10m)));
                lines.Add(Line(6, unmapped, G(10m)));
                break;
            case "unavailable":
                lines = [Line(1, unmapped, G(10m))];
                break;
        }

        return (Recipe(4, name == "entered" ? 500 : null, [.. lines]), ProductMap(flour, egg, salt, unmapped));
    }

    [Theory]
    [MemberData(nameof(NoOpRecipes))]
    public void WithoutATableOrADishType_TheResultIsUnchanged(string name)
    {
        var (recipe, products) = NoOpCase(name);

        var plain = NutritionCalculator.Calculate(recipe, products);
        var noDishType = NutritionCalculator.Calculate(recipe, products, Table);
        var noTable = NutritionCalculator.Calculate(recipe with { DishType = DishType.Bread }, products, null);

        foreach (var result in new[] { plain, noDishType, noTable })
        {
            result.Status.ShouldBe(plain.Status);
            result.Total.ShouldBe(plain.Total);
            result.PerServing.ShouldBe(plain.PerServing);
            result.Per100G.ShouldBe(plain.Per100G);
            result.TotalGrams.ShouldBe(plain.TotalGrams);
            result.Lines.ShouldBe(plain.Lines);
            // The hash covers the dish type when there is one (E2), whatever the table.
            result.InputHash.SequenceEqual(plain.InputHash).ShouldBe(!ReferenceEquals(result, noTable));
            result.EstimatedFinalWeightGrams.ShouldBeNull();
            result.Per100GSource.ShouldBe(recipe.FinalWeightGrams > 0 ? Per100GSource.Entered : null);
            result.EstimateSkipReason.ShouldNotBeNull();
        }
    }

    [Theory]
    [InlineData("high", NutritionStatus.High)]
    [InlineData("medium", NutritionStatus.Medium)]
    public void TheNoOpFixtures_DoGetAnEstimate_WhenBothAreGiven(string name, NutritionStatus status)
    {
        var (recipe, products) = NoOpCase(name);

        var result = NutritionCalculator.Calculate(recipe with { DishType = DishType.Bread }, products, Table);

        result.Status.ShouldBe(status);
        result.EstimatedFinalWeightGrams.ShouldNotBeNull();
        result.Per100GSource.ShouldBe(Per100GSource.Estimated);
    }

    // ---------------------------------------------------------------- an entered weight wins

    [Fact]
    public void AnEnteredFinalWeight_Wins_AndNoEstimateIsMade()
    {
        var (recipe, products) = Build(DishType.Oven, Roast());

        var result = NutritionCalculator.Calculate(recipe with { FinalWeightGrams = 400 }, ProductMap(products), Table);

        result.Total!.EnergyKcal.ShouldBe(1330m);
        result.Per100G!.EnergyKcal.ShouldBe(332.5m); // 1330 x 100 / 400
        result.Per100GSource.ShouldBe(Per100GSource.Entered);
        result.EstimatedFinalWeightGrams.ShouldBeNull();
    }

    // ---------------------------------------------------------------- exclusions

    [Fact]
    public void TheRoast_IsAValidStartingPoint() => ShouldBeEstimated(Run(DishType.Oven, Roast()), 526m);

    [Fact]
    public void NoTable_GivesNoEstimate() => ShouldHaveNoEstimate(RunWith(null, DishType.Oven, Roast()));

    [Fact]
    public void AnEmptyTable_GivesNoEstimate() => ShouldHaveNoEstimate(RunWith(CookingYieldTable.Empty, DishType.Oven, Roast()));

    [Theory]
    [InlineData(null)]
    [InlineData(DishType.Soup)]
    [InlineData(DishType.Stew)]
    [InlineData(DishType.Sauce)]
    [InlineData((DishType)99)]
    public void TheseDishTypes_GiveNoEstimate(DishType? dishType) => ShouldHaveNoEstimate(Run(dishType, Roast()));

    [Fact]
    public void ALowStatus_GivesNoEstimate()
    {
        var unmapped = Product(9, null, NutritionMatchStatus.Unmatched);

        var result = Run(DishType.Oven, [.. Roast(), (Item(3, YieldGroup.NoChange), G(10m)), (unmapped, G(10m))]);

        result.Status.ShouldBe(NutritionStatus.Low);
        ShouldHaveNoEstimate(result);
    }

    [Fact]
    public void AnUnavailableStatus_GivesNoEstimate()
    {
        var unmapped = Product(9, null, NutritionMatchStatus.Unmatched);

        var result = Run(DishType.Oven, [.. Roast(), (unmapped, G(10m)), (unmapped, G(10m)), (unmapped, G(10m))]);

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        ShouldHaveNoEstimate(result);
    }

    [Theory]
    [InlineData(DishType.Oven)]
    [InlineData(DishType.Bread)]
    public void ACalculatedLineWithoutAYieldGroup_GivesNoEstimate(DishType dishType) =>
        ShouldHaveNoEstimate(Run(dishType, [.. Roast(), (Item(3, null), G(10m))]));

    [Fact]
    public void ANegligibleLineWithoutAYieldGroup_DoesNotBlockTheEstimate()
    {
        var result = Run(DishType.Oven, [.. Roast(), (Salt(), Quantity.ToTaste)]);

        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        ShouldBeEstimated(result, 526m);
    }

    [Fact]
    public void AGroupWithoutAFactorForTheMethod_GivesNoEstimate() =>
        ShouldHaveNoEstimate(Run(DishType.Grill, (Item(1, YieldGroup.Eggs), G(100m))));

    [Fact]
    public void FishSteamed_GetsAnEstimate() =>
        ShouldBeEstimated(Run(DishType.Steam, (Item(1, YieldGroup.Fish), G(100m))), 80m);

    // ---------------------------------------------------------------- plausibility bounds

    /// <summary>One 1000 g line in an Oven recipe with a single factor, so estimate ÷ raw is exactly that factor.</summary>
    private static NutritionResult WithYield(decimal factor) =>
        RunWith(
            new CookingYieldTable([new IngredientYieldFactor(YieldGroup.RedMeat, CookingMethod.Oven, factor)], []),
            DishType.Oven,
            (Item(1, YieldGroup.RedMeat), G(1000m)));

    [Theory]
    [InlineData(0.4, 400)]
    [InlineData(3.0, 3000)]
    public void AYieldRatioOnTheBound_IsAllowed(double factor, int expected) =>
        ShouldBeEstimated(WithYield((decimal)factor), expected);

    [Theory]
    [InlineData(0.3999)]
    [InlineData(3.0001)]
    public void AYieldRatioBeyondTheBound_GivesNoEstimate(double factor) =>
        ShouldHaveNoEstimate(WithYield((decimal)factor));

    [Fact]
    public void ExactlyNineHundredKcalPer100G_GivesNoEstimate()
    {
        var result = Run(DishType.NoCook, (Item(1, YieldGroup.NoChange, 900m), G(100m)));

        result.Total.ShouldNotBeNull();
        ShouldSkip(result, EstimateSkipReason.KcalTooHigh);
    }

    [Fact]
    public void JustBelowNineHundredKcalPer100G_IsEstimated()
    {
        var result = Run(DishType.NoCook, (Item(1, YieldGroup.NoChange, 899.999m), G(100m)));

        ShouldBeEstimated(result, 100m);
        result.Per100G!.EnergyKcal.ShouldBe(899.999m);
    }

    [Fact]
    public void AboveNineHundredKcalPer100G_GivesNoEstimate()
    {
        var result = Run(DishType.NoCook, (Item(1, YieldGroup.NoChange, 900.001m), G(100m)));

        result.Total.ShouldNotBeNull();
        ShouldHaveNoEstimate(result);
    }

    // ---------------------------------------------------------------- ingredient method

    [Fact]
    public void TheIngredientMethod_SumsGramsTimesTheFactorOfEachGroup()
    {
        var result = Run(DishType.Oven, [.. Roast(), (Item(3, YieldGroup.Mushrooms), G(100m))]);

        ShouldBeEstimated(result, 608m); // 500 x 0.72 + 200 x 0.83 + 100 x 0.82
    }

    [Fact]
    public void ACountedCookingLiquid_IsLeftOutOfTheWeight_ButKeepsItsEnergy()
    {
        var wine = Item(3, YieldGroup.CookingLiquid, 80m);

        var result = Run(DishType.Oven, [.. Roast(), (wine, G(500m))]);

        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        result.Total!.EnergyKcal.ShouldBe(1730m); // 1250 + 80 + 400
        ShouldBeEstimated(result, 526m);
    }

    [Fact]
    public void ACountedCookingLiquid_IsNotPartOfTheRawWeightOfTheRatioCheck()
    {
        // With the 2000 g of stock in the raw weight the ratio would be 360 / 2500 = 0.144 and the estimate dropped.
        var result = Run(DishType.Oven, (Item(1, YieldGroup.RedMeat), G(500m)), (Item(3, YieldGroup.CookingLiquid, 5m), G(2000m)));

        ShouldBeEstimated(result, 360m);
    }

    [Fact]
    public void NegligibleLines_AddNothingToTheIngredientMethod()
    {
        var result = Run(DishType.Oven, [.. Roast(), (Water(3), G(1000m)), (Salt(), G(5m))]);

        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        result.Lines[3].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        ShouldBeEstimated(result, 526m);
    }

    [Fact]
    public void BoiledRice_HasARatioAboveTwo_AndIsAccepted() =>
        ShouldBeEstimated(Run(DishType.Boil, (Item(1, YieldGroup.Rice, 350m), G(200m))), 588m);

    // ---------------------------------------------------------------- dish method

    [Fact]
    public void TheDishMethod_CountsEveryCalculatedGramAndTheNegligibleLiquids()
    {
        var result = Run(
            DishType.Bread,
            (Flr(), G(500m)),
            (Item(3, YieldGroup.CookingLiquid, 40m), G(100m)), // counted liquid
            (Water(4), G(300m))); // negligible liquid

        ShouldBeEstimated(result, 810m); // (500 + 100 + 300) x 0.90
    }

    [Fact]
    public void ANegligibleLiquidInMillilitres_CountsThroughItsDensity()
    {
        var water = Water(4) with { DensityGPerMl = 1m, DensitySource = DensitySource.Default };

        var result = Run(DishType.Bread, (Flr(), G(500m)), (water, Quantity.Of(300m, Unit.Millilitre)));

        ShouldBeEstimated(result, 720m); // (500 + 300) x 0.90
    }

    [Theory]
    [InlineData(null)]
    [InlineData(YieldGroup.NoChange)]
    public void NegligibleWaterOutsideTheLiquidGroup_IsIgnored(YieldGroup? group) =>
        ShouldBeEstimated(Run(DishType.Bread, (Flr(), G(500m)), (Water(4, group), G(300m))), 450m);

    public static TheoryData<bool, string> LiquidsWithoutAnAmount => new()
    {
        { false, "toTaste" },
        { false, "unspecified" },
        { false, "nullAmount" },
        { true, "toTaste" },
        { true, "unspecified" },
        { true, "nullAmount" },
    };

    [Theory]
    [MemberData(nameof(LiquidsWithoutAnAmount))]
    public void ALiquidWithoutItsOwnAmount_GivesNoEstimate_EvenWithADefaultAmount(bool negligible, string amount)
    {
        var liquid = (negligible ? Water(3) : Item(3, YieldGroup.CookingLiquid, 40m)) with { DefaultAmountGrams = 200m };
        var quantity = amount switch
        {
            "toTaste" => Quantity.ToTaste,
            "unspecified" => new Quantity(null, null, Unit.Unspecified),
            _ => new Quantity(null, null, Unit.Gram),
        };

        var result = Run(DishType.Bread, (Flr(), G(500m)), (liquid, quantity));

        result.Status.ShouldBeOneOf(NutritionStatus.High, NutritionStatus.Medium);
        result.Lines[1].Outcome.ShouldBe(negligible ? NutritionLineOutcome.Negligible : NutritionLineOutcome.Calculated);
        result.Lines[1].Conversion!.Grams.ShouldBe(200m);
        ShouldHaveNoEstimate(result);
    }

    [Fact]
    public void ANegligibleLiquidInMillilitresWithoutADensity_GivesNoEstimate()
    {
        var result = Run(DishType.Bread, (Flr(), G(500m)), (Water(4), Quantity.Of(300m, Unit.Millilitre)));

        result.Lines[1].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        result.Status.ShouldBe(NutritionStatus.High);
        ShouldHaveNoEstimate(result);
    }

    [Fact]
    public void ANoCookDish_WeighsItsRawIngredients()
    {
        var result = Run(DishType.NoCook, [.. Roast(), (Water(3), G(100m))]);

        ShouldBeEstimated(result, 800m);
    }

    // ---------------------------------------------------------------- no-cook dishes with a dry starch (plan section 2.5)

    private static readonly YieldGroup[] Starches =
    [
        YieldGroup.DryBeans, YieldGroup.DryLentils, YieldGroup.DryPeas, YieldGroup.Rice, YieldGroup.Pasta, YieldGroup.EggPasta,
        YieldGroup.Barley, YieldGroup.Buckwheat, YieldGroup.Millet, YieldGroup.Quinoa, YieldGroup.Oats, YieldGroup.WheatGrain, YieldGroup.Meal,
    ];

    public static TheoryData<YieldGroup> DryStarches => [.. Starches];

    [Fact]
    public void ANoCookDishWithRice_GetsNoEstimate()
    {
        var result = Run(DishType.NoCook, [.. Roast(), (Item(3, YieldGroup.Rice, 350m), G(100m))]);

        result.Status.ShouldBe(NutritionStatus.High);
        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Calculated);
        result.Total.ShouldNotBeNull();
        ShouldHaveNoEstimate(result);
    }

    [Theory]
    [MemberData(nameof(DryStarches))]
    public void ANoCookDishWithAnyDryStarch_GetsNoEstimate(YieldGroup group) =>
        ShouldHaveNoEstimate(Run(DishType.NoCook, [.. Roast(), (Item(3, group), G(100m))]));

    [Fact]
    public void OnlyTheThirteenDryStarchGroups_AreDryStarches() =>
        Enum.GetValues<YieldGroup>().Where(CookingYieldTable.IsDryStarch).ShouldBe(Starches, ignoreOrder: true);

    [Fact]
    public void ANoCookDishWithBeansLabelledNoChange_IsEstimated() =>
        ShouldBeEstimated(Run(DishType.NoCook, [.. Roast(), (Item(3, YieldGroup.NoChange), G(100m))]), 800m);

    [Fact]
    public void ANegligibleLineOfADryStarchGroup_DoesNotBlockTheNoCookEstimate()
    {
        var result = Run(DishType.NoCook, [.. Roast(), (Water(3, YieldGroup.Rice), G(100m))]);

        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        ShouldBeEstimated(result, 700m);
    }

    [Fact]
    public void AnOptionalDryStarchLine_DoesNotBlockTheNoCookEstimate()
    {
        var (recipe, products) = Build(DishType.NoCook, Roast());
        var rice = Item(3, YieldGroup.Rice);
        recipe = recipe with { Lines = [.. recipe.Lines, Line(3, rice, G(100m), optional: true)] };

        var result = NutritionCalculator.Calculate(recipe, ProductMap([.. products, rice]), Table);

        ShouldBeEstimated(result, 700m);
    }

    [Theory]
    [InlineData(DishType.Oven, 820)] // 500 x 0.72 + 200 x 0.83 + 100 x 2.94 (the Cooked factor)
    [InlineData(DishType.RicePudding, 1200)] // (500 + 200 + 100) x 1.50
    public void RiceInACookedDish_IsStillEstimated(DishType dishType, int expected) =>
        ShouldBeEstimated(Run(dishType, [.. Roast(), (Item(3, YieldGroup.Rice), G(100m))]), expected);

    [Fact]
    public void AnEnteredFinalWeight_OnANoCookDishWithRice_IsUsed()
    {
        var (recipe, products) = Build(DishType.NoCook, (Item(1, YieldGroup.Rice, 350m), G(200m)));

        var result = NutritionCalculator.Calculate(recipe with { FinalWeightGrams = 500 }, ProductMap(products), Table);

        result.Per100GSource.ShouldBe(Per100GSource.Entered);
        result.Per100G!.EnergyKcal.ShouldBe(140m);
        result.EstimatedFinalWeightGrams.ShouldBeNull();
    }

    // ---------------------------------------------------------------- worked example, recipe 41354

    private static NutritionResult BakedPorkNeck(YieldGroup wineGroup)
    {
        // Energies chosen so the recipe totals 3027.77 kcal: pork 1800, mushrooms 60, onion 88, carrot 26, oil 486,
        // kashkaval 484.65, pepper 2, wine 81.12.
        return Run(
            DishType.Oven,
            (Item(1, YieldGroup.RedMeat, 250m), G(720m)),
            (Item(2, YieldGroup.Mushrooms, 30m), G(200m)),
            (Item(3, YieldGroup.Vegetables, 40m), G(220m)),
            (Item(4, YieldGroup.Vegetables, 40m), G(65m)),
            (Item(5, YieldGroup.NoChange, 900m), G(54m)),
            (Item(6, YieldGroup.NoChange, 484.65m), G(100m)),
            (Item(7, YieldGroup.NoChange, 250m), G(0.8m)),
            (Item(8, wineGroup, 80m), G(101.4m)));
    }

    [Fact]
    public void Recipe41354_BakedPorkNeck_WeighsAbout1074G_And282KcalPer100G()
    {
        var result = BakedPorkNeck(YieldGroup.CookingLiquid);

        result.Status.ShouldBe(NutritionStatus.High);
        result.Total!.EnergyKcal.ShouldBe(3027.77m);
        ShouldBeEstimated(result, 1073.750m);
        result.Per100G!.EnergyKcal.ShouldBe(281.981m);
    }

    [Fact]
    public void Recipe41354_WithTheWineAsNoChange_WeighsMore()
    {
        var result = BakedPorkNeck(YieldGroup.NoChange);

        result.Total!.EnergyKcal.ShouldBe(3027.77m);
        ShouldBeEstimated(result, 1175.150m); // 1073.75 + 101.4
    }

    // ---------------------------------------------------------------- skip reasons (one per value, and their order)

    private static void ShouldSkip(NutritionResult result, EstimateSkipReason reason)
    {
        result.EstimateSkipReason.ShouldBe(reason);
        result.EstimatedFinalWeightGrams.ShouldBeNull();
    }

    private static NutritionProductInput Unmapped() => Product(9, null, NutritionMatchStatus.Unmatched);

    [Fact]
    public void Skip_EnteredWeight_BeatsEveryOtherReason_AndAnUnavailableStatus()
    {
        var (recipe, products) = Build(null, (Unmapped(), G(10m)));
        var entered = recipe with { FinalWeightGrams = 400 };

        var result = NutritionCalculator.Calculate(entered, ProductMap(products), null);

        result.Status.ShouldBe(NutritionStatus.Unavailable);
        ShouldSkip(result, EstimateSkipReason.EnteredWeight);
    }

    [Fact]
    public void Skip_AZeroEnteredWeight_IsNotAnEnteredWeight()
    {
        var (recipe, products) = Build(DishType.Oven, Roast());

        var result = NutritionCalculator.Calculate(recipe with { FinalWeightGrams = 0 }, ProductMap(products), Table);

        ShouldBeEstimated(result, 526m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DishType.Oven)]
    [InlineData(DishType.Soup)]
    public void Skip_NoTable_ComesBeforeTheDishType(DishType? dishType) =>
        ShouldSkip(RunWith(null, dishType, Roast()), EstimateSkipReason.NoTable);

    [Fact]
    public void Skip_NoDishType_ComesBeforeTheStatus() =>
        ShouldSkip(Run(null, (Unmapped(), G(10m))), EstimateSkipReason.NoDishType);

    [Theory]
    [InlineData(DishType.Soup)]
    [InlineData(DishType.Stew)]
    [InlineData(DishType.Sauce)]
    public void Skip_LiquidDish_ComesBeforeTheStatus(DishType dishType) =>
        ShouldSkip(Run(dishType, (Unmapped(), G(10m))), EstimateSkipReason.LiquidDish);

    [Fact]
    public void Skip_StatusTooLow_ComesBeforeTheYieldGroups()
    {
        var result = Run(DishType.Oven, (Item(1, null), G(10m)), (Unmapped(), G(10m)));

        result.Status.ShouldBeOneOf(NutritionStatus.Low, NutritionStatus.Unavailable);
        ShouldSkip(result, EstimateSkipReason.StatusTooLow);
    }

    [Fact]
    public void Skip_MissingYieldGroup_ComesBeforeTheNoCookStarch() =>
        ShouldSkip(
            Run(DishType.NoCook, (Item(1, YieldGroup.Rice), G(100m)), (Item(2, null), G(10m))),
            EstimateSkipReason.MissingYieldGroup);

    [Fact]
    public void Skip_NoCookDryStarch() =>
        ShouldSkip(Run(DishType.NoCook, [.. Roast(), (Item(3, YieldGroup.Rice), G(100m))]), EstimateSkipReason.NoCookDryStarch);

    [Theory]
    [InlineData(DishType.Grill)] // cooking method without a factor for the group
    [InlineData(DishType.Cake)] // whole dish without a dish factor
    [InlineData((DishType)99)]
    public void Skip_MissingFactor(DishType dishType) =>
        ShouldSkip(Run(dishType, (Item(1, YieldGroup.Eggs), G(100m))), EstimateSkipReason.MissingFactor);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Skip_LiquidWithoutAmount(bool negligible)
    {
        var liquid = negligible ? Water(3) : Item(3, YieldGroup.CookingLiquid, 40m);

        ShouldSkip(
            Run(DishType.Bread, (Flr(), G(500m)), (liquid with { DefaultAmountGrams = 200m }, Quantity.ToTaste)),
            EstimateSkipReason.LiquidWithoutAmount);
    }

    [Fact]
    public void Skip_NotConvertible() =>
        ShouldSkip(
            Run(DishType.Bread, (Flr(), G(500m)), (Water(4), Quantity.Of(300m, Unit.Millilitre))),
            EstimateSkipReason.NotConvertible);

    [Fact]
    public void Skip_NonPositive_WhenOnlyTheCookingLiquidIsCounted() =>
        ShouldSkip(Run(DishType.Oven, (Item(1, YieldGroup.CookingLiquid, 40m), G(500m))), EstimateSkipReason.NonPositive);

    [Theory]
    [InlineData(0.3999)]
    [InlineData(3.0001)]
    public void Skip_RatioOutOfRange(double factor) =>
        ShouldSkip(WithYield((decimal)factor), EstimateSkipReason.RatioOutOfRange);

    [Fact]
    public void Skip_KcalTooHigh() =>
        ShouldSkip(Run(DishType.NoCook, (Item(1, YieldGroup.NoChange, 900.001m), G(100m))), EstimateSkipReason.KcalTooHigh);

    // ---------------------------------------------------------------- meal cooked in liquid (porridge)

    private static NutritionProductInput Meal(int id = 30) => Item(id, YieldGroup.Meal, 360m);

    public static TheoryData<string> Liquids => new()
    {
        "waterWithAmount",
        "waterToTaste",
        "waterUnspecified",
        "optionalWater",
        "countedStock",
    };

    private static NutritionResult Porridge(DishType dishType, string liquid)
    {
        var (recipe, products) = Build(dishType, (Meal(), G(200m)));
        var product = liquid == "countedStock" ? Item(31, YieldGroup.CookingLiquid, 5m) : Water(31);
        var quantity = liquid switch
        {
            "waterToTaste" => Quantity.ToTaste,
            "waterUnspecified" => Quantity.Unspecified,
            _ => G(800m),
        };
        recipe = recipe with { Lines = [.. recipe.Lines, Line(2, product, quantity, optional: liquid == "optionalWater")] };

        return NutritionCalculator.Calculate(recipe, ProductMap([.. products, product]), Table);
    }

    [Theory]
    [MemberData(nameof(Liquids))]
    public void Skip_MealCookedInLiquid(string liquid)
    {
        var result = Porridge(DishType.Boil, liquid);

        result.Status.ShouldBeOneOf(NutritionStatus.High, NutritionStatus.Medium);
        result.Total.ShouldNotBeNull();
        ShouldSkip(result, EstimateSkipReason.MealCookedInLiquid);
    }

    [Theory]
    [InlineData(DishType.Boil)]
    [InlineData(DishType.Steam)]
    [InlineData(DishType.Braise)]
    [InlineData(DishType.PanFry)]
    [InlineData(DishType.Oven)]
    [InlineData(DishType.Grill)]
    [InlineData(DishType.DeepFry)]
    public void EveryIngredientMethod_SkipsAPorridge(DishType dishType) =>
        ShouldSkip(Porridge(dishType, "waterWithAmount"), EstimateSkipReason.MealCookedInLiquid);

    [Fact]
    public void BoiledMealWithoutALiquid_IsEstimated() =>
        ShouldBeEstimated(Run(DishType.Boil, (Meal(), G(200m))), 200m);

    [Fact]
    public void AnOvenRecipeWithAMealCoatingAndNoLiquid_CountsTheMealAtFactorOne() =>
        ShouldBeEstimated(Run(DishType.Oven, [.. Roast(), (Meal(), G(30m))]), 556m);

    [Fact]
    public void ANegligibleOnlyMealLine_WithWater_DoesNotTriggerThePorridgeRule()
    {
        var result = Run(DishType.Oven, [.. Roast(), (Water(3, YieldGroup.Meal), G(10m)), (Water(4), G(500m))]);

        result.Lines[2].Outcome.ShouldBe(NutritionLineOutcome.Negligible);
        ShouldBeEstimated(result, 526m);
    }

    [Theory]
    [InlineData(DishType.Bread, 900)] // (200 + 800) x 0.90
    [InlineData(DishType.Cake, 900)]
    [InlineData(DishType.SemolinaPudding, 880)] // (200 + 800) x 0.88
    public void ADishMethodRecipeWithMealAndWater_UsesTheDishFactor(DishType dishType, int expected)
    {
        var table = new CookingYieldTable(
            [],
            [
                new DishYieldFactor(DishType.Bread, 0.90m),
                new DishYieldFactor(DishType.Cake, 0.90m),
                new DishYieldFactor(DishType.SemolinaPudding, 0.88m),
            ]);

        ShouldBeEstimated(RunWith(table, dishType, (Meal(), G(200m)), (Water(31), G(800m))), expected);
    }

    [Fact]
    public void Skip_MissingYieldGroup_ComesBeforeThePorridgeRule() =>
        ShouldSkip(
            Run(DishType.Boil, (Meal(), G(200m)), (Water(31), G(800m)), (Item(2, null), G(10m))),
            EstimateSkipReason.MissingYieldGroup);

    [Fact]
    public void Skip_StatusTooLow_ComesBeforeThePorridgeRule() =>
        ShouldSkip(
            Run(DishType.Boil, (Meal(), G(10m)), (Water(31), G(800m)), (Unmapped(), G(10m))),
            EstimateSkipReason.StatusTooLow);

    [Fact]
    public void Skip_LiquidDish_ComesBeforeThePorridgeRule() =>
        ShouldSkip(Porridge(DishType.Soup, "waterWithAmount"), EstimateSkipReason.LiquidDish);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANoCookDishWithMeal_IsANoCookDryStarch_WithOrWithoutWater(bool water)
    {
        (NutritionProductInput, Quantity)[] lines = water
            ? [(Meal(), G(200m)), (Water(31), G(800m))]
            : [(Meal(), G(200m))];

        ShouldSkip(Run(DishType.NoCook, lines), EstimateSkipReason.NoCookDryStarch);
    }

    // ---------------------------------------------------------------- the stored write

    private static RecipeNutritionWrite WriteOf(decimal? estimate) => RecipeNutritionWrite.From(
        Run(DishType.Oven, Roast()) with { EstimatedFinalWeightGrams = estimate }, NutritionTrigger.Import, Stamp);

    [Fact]
    public void TheWrite_CopiesTheEstimateOfTheResult()
    {
        RecipeNutritionWrite.From(Run(DishType.Oven, Roast()), NutritionTrigger.Import, Stamp)
            .EstimatedFinalWeightGrams.ShouldBe(526m);
        WriteOf(null).EstimatedFinalWeightGrams.ShouldBeNull();
    }

    [Fact]
    public void TheWrite_DropsAnEstimateThatDoesNotFitTheColumn()
    {
        WriteOf(999_999m).EstimatedFinalWeightGrams.ShouldBe(999_999m);
        WriteOf(999_999.001m).EstimatedFinalWeightGrams.ShouldBeNull();
    }

    // ---------------------------------------------------------------- rounding

    [Fact]
    public void TheEstimate_IsRoundedAwayFromZeroTo3Decimals_AndPer100GUsesTheRoundedValue()
    {
        var table = new CookingYieldTable([new IngredientYieldFactor(YieldGroup.RedMeat, CookingMethod.Oven, 0.5m)], []);

        // 100.001 x 0.5 = 50.0005 -> 50.001 (to even would give 50.000).
        var result = RunWith(table, DishType.Oven, (Item(1, YieldGroup.RedMeat, 400m), G(100.001m)));

        ShouldBeEstimated(result, 50.001m);
        result.Per100G!.EnergyKcal.ShouldBe(799.992m); // 400.004 / 0.50001; the unrounded 50.0005 g would give 800.000
    }
}
