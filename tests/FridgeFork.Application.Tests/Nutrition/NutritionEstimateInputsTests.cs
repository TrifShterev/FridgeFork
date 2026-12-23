using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Tests.Nutrition.Review;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// Final-weight plan phase E2: what the estimate reads (dish type, yield groups, table) in the input hash, the table
/// fingerprint, the effective label rule, the recalculation run with the real table and the embedded resource.
/// </summary>
public sealed class NutritionEstimateInputsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The hash of <see cref="Scenario"/> without a dish type at calculation version 5. The table and the yield groups are
    /// not part of it, so changing them must not make a recipe without a dish type stale.
    /// </summary>
    private const string NoDishTypeHash = "1226175ac4c26c8d289b3cf2be112fda8677d582d62f5c78a6a893fcbb0396a3";

    private static readonly IngredientYieldFactor[] Ingredients =
    [
        new(YieldGroup.NoChange, CookingMethod.Any, 1.00m),
        new(YieldGroup.Eggs, CookingMethod.Oven, 0.95m),
    ];

    private static readonly DishYieldFactor[] Dishes = [new(DishType.Bread, 0.90m)];

    private static readonly CookingYieldTable Table = new(Ingredients, Dishes);

    private static (NutritionRecipeInput Recipe, Dictionary<Guid, NutritionProductInput> Products) Scenario(
        DishType? dishType = null,
        YieldGroup? flourGroup = null,
        YieldGroup? eggGroup = null)
    {
        var flour = Flour() with { YieldGroup = flourGroup };
        var egg = Egg() with { YieldGroup = eggGroup };
        var salt = Salt();
        var recipe = Recipe(
            4,
            null,
            Line(1, flour, Quantity.Of(2m, Unit.TeaCup)),
            Line(2, egg, Quantity.Range(2m, 3m, Unit.Piece)),
            Line(3, salt, Quantity.ToTaste),
            Line(4, flour, Quantity.Of(2m, Unit.Tablespoon), optional: true)) with
        { DishType = dishType };
        return (recipe, ProductMap(flour, egg, salt));
    }

    private static string Hash(
        CookingYieldTable? table,
        DishType? dishType = null,
        YieldGroup? flourGroup = null,
        YieldGroup? eggGroup = null)
    {
        var (recipe, products) = Scenario(dishType, flourGroup, eggGroup);
        return Convert.ToHexStringLower(NutritionInputHash.Compute(recipe, products, table));
    }

    // ---------------------------------------------------------------- hash without a dish type

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, YieldGroup.NoChange)]
    [InlineData(true, YieldGroup.NoChange)]
    [InlineData(true, YieldGroup.Eggs)]
    public void WithoutADishType_TheTableAndGroups_DoNotChangeTheHash_AtTheSameVersion(bool withTable, YieldGroup? group)
    {
        Hash(withTable ? Table : null, dishType: null, group, group).ShouldBe(NoDishTypeHash);
        Hash(withTable ? CookingYieldTable.Empty : null, dishType: null, group, group).ShouldBe(NoDishTypeHash);
    }

    // ---------------------------------------------------------------- hash with a dish type

    [Fact]
    public void SettingOrChangingTheDishType_ChangesTheHash()
    {
        var bread = Hash(Table, DishType.Bread);

        bread.ShouldNotBe(NoDishTypeHash);
        Hash(Table, DishType.Oven).ShouldNotBe(bread);
        Hash(Table, DishType.Bread).ShouldBe(bread);
    }

    [Fact]
    public void WithADishType_NoTableAndATable_Differ() =>
        Hash(null, DishType.Bread).ShouldNotBe(Hash(Table, DishType.Bread));

    public static TheoryData<string, CookingYieldTable> OtherTables => new()
    {
        {
            "one factor",
            new CookingYieldTable(Ingredients, [new(DishType.Bread, 0.91m)])
        },
        {
            "one ingredient factor",
            new CookingYieldTable([Ingredients[0], new(YieldGroup.Eggs, CookingMethod.Oven, 0.94m)], Dishes)
        },
        {
            "one added row",
            new CookingYieldTable([.. Ingredients, new(YieldGroup.Fish, CookingMethod.Oven, 0.80m)], Dishes)
        },
        {
            "one removed row",
            new CookingYieldTable([Ingredients[0]], Dishes)
        },
    };

    [Theory]
    [MemberData(nameof(OtherTables))]
    public void WithADishType_AnotherTable_ChangesTheHash(string change, CookingYieldTable other)
    {
        Hash(other, DishType.Bread).ShouldNotBe(Hash(Table, DishType.Bread), change);
        other.Fingerprint.ShouldNotBe(Table.Fingerprint, change);
    }

    [Fact]
    public void WithADishType_AProductGroupSetOrChanged_ChangesTheHash()
    {
        var none = Hash(Table, DishType.Oven);
        var noChange = Hash(Table, DishType.Oven, flourGroup: YieldGroup.NoChange);
        var eggs = Hash(Table, DishType.Oven, flourGroup: YieldGroup.Eggs);

        noChange.ShouldNotBe(none);
        eggs.ShouldNotBe(noChange);
    }

    // ---------------------------------------------------------------- fingerprint

    [Fact]
    public void Fingerprint_IgnoresRowOrderAndTrailingZeros()
    {
        var reordered = new CookingYieldTable(
            [new(YieldGroup.Eggs, CookingMethod.Oven, 0.950m), new(YieldGroup.NoChange, CookingMethod.Any, 1m)],
            [new(DishType.Bread, 0.9000m)]);

        reordered.Fingerprint.ShouldBe(Table.Fingerprint);
        new CookingYieldTable([new(YieldGroup.Fish, CookingMethod.Oven, 1.5m)], []).Fingerprint
            .ShouldBe(new CookingYieldTable([new(YieldGroup.Fish, CookingMethod.Oven, 1.50m)], []).Fingerprint);
    }

    [Fact]
    public void Fingerprint_OfEmpty_IsStable()
    {
        CookingYieldTable.Empty.Fingerprint.ShouldBe(new CookingYieldTable([], []).Fingerprint);
        CookingYieldTable.Empty.Fingerprint.Length.ShouldBe(64);
        CookingYieldTable.Empty.Fingerprint.ShouldNotBe(Table.Fingerprint);
    }

    // ---------------------------------------------------------------- effective labels

    [Theory]
    [InlineData(LabelSource.Ai, LabelConfidence.Low, false)]
    [InlineData(LabelSource.Ai, LabelConfidence.High, true)]
    [InlineData(LabelSource.Ai, null, true)]
    [InlineData(LabelSource.Rule, LabelConfidence.High, true)]
    [InlineData(LabelSource.Rule, LabelConfidence.Low, true)]
    [InlineData(LabelSource.Admin, null, true)]
    [InlineData(LabelSource.Admin, LabelConfidence.Low, true)]
    [InlineData(null, null, true)]
    public void Effective_DropsOnlyALowConfidenceAiLabel(LabelSource? source, LabelConfidence? confidence, bool kept) =>
        NutritionLabel.Effective<DishType>(DishType.Bread, source, confidence).ShouldBe(kept ? DishType.Bread : null);

    [Theory]
    [InlineData(LabelSource.Ai, LabelConfidence.Low, null)]
    [InlineData(LabelSource.Ai, LabelConfidence.High, YieldGroup.Eggs)]
    [InlineData(LabelSource.Admin, null, YieldGroup.Eggs)]
    public void TheReviewProductInput_AppliesTheEffectiveRuleToTheYieldGroup(
        LabelSource source, LabelConfidence? confidence, YieldGroup? expected)
    {
        var profile = NutritionReviewData.Profile(null, NutritionMatchStatus.Unmatched) with
        {
            YieldGroup = YieldGroup.Eggs,
            YieldGroupSource = source,
            YieldGroupConfidence = confidence,
        };

        NutritionReviewData.Product(Guid.NewGuid(), profile).ToInput().YieldGroup.ShouldBe(expected);
    }

    // ---------------------------------------------------------------- the recalculation run

    [Fact]
    public async Task ARun_WithTheCommittedTable_StoresAnEstimate_AndWithAnEmptyOneDoesNot_WithADifferentHash()
    {
        var flour = Flour() with { YieldGroup = YieldGroup.NoChange };
        var recipe = Recipe(4, null, Line(1, flour, Quantity.Of(500m, Unit.Gram))) with { DishType = DishType.Bread };
        var reader = new SingleRecipeReader(recipe, flour);
        var table = CookingYieldTableLoader.Load();

        var (with, withHash) = await RunAsync(reader, table, recipe.RecipeId);
        var (without, withoutHash) = await RunAsync(reader, CookingYieldTable.Empty, recipe.RecipeId);

        with.EstimatedFinalWeightGrams.ShouldBe(450m);
        without.EstimatedFinalWeightGrams.ShouldBeNull();
        withHash.ShouldNotBe(withoutHash);
    }

    private static async Task<(NutritionResult Result, byte[] StoredHash)> RunAsync(INutritionInputReader reader, CookingYieldTable table, Guid id)
    {
        var store = new FakeNutritionStore();
        var sink = new CapturingSink();

        await NutritionRecalculationService.RunAsync(reader, store, table, [id], NutritionTrigger.Import, false, sink, Token);

        return (sink.Result!, store.Upserts.ShouldHaveSingleItem().ShouldHaveSingleItem().InputHash);
    }

    private sealed class CapturingSink : INutritionResultSink
    {
        public NutritionResult? Result { get; private set; }

        public void Add(NutritionRecipeInput recipe, NutritionResult result, IReadOnlyDictionary<Guid, NutritionProductInput> products) => Result = result;
    }

    private sealed class SingleRecipeReader(NutritionRecipeInput recipe, NutritionProductInput product) : INutritionInputReader
    {
        public Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            Task.FromResult(new NutritionInputBatch([recipe], ProductMap(product)));
    }

    // ---------------------------------------------------------------- the embedded table

    [Fact]
    public void TheInfrastructureAssembly_EmbedsTheCommittedTable_WithAllItsRows()
    {
        typeof(CookingYieldTableLoader).Assembly.GetManifestResourceNames()
            .ShouldContain("FridgeFork.Nutrition.CookingYields.json");

        var table = CookingYieldTableLoader.Load();

        table.IngredientFactors.Count.ShouldBe(88);
        table.DishFactors.Count.ShouldBe(19);
    }
}
