using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Retailers;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

public sealed class UnitWeightPureTests
{
    private static FoodPortion Ml(decimal grams, decimal ml, Unit? unit = Unit.Millilitre) => Portion("d", unit, 1, grams, ml);

    [Fact]
    public void Density_IsTheMedian_WithinTheBounds()
    {
        UnitWeightStage.Density([Ml(50, 100), Ml(90, 100), Ml(150, 100)]).ShouldBe(0.9m);
        UnitWeightStage.Density([Ml(5, 100), Ml(50, 100), Ml(400, 100)]).ShouldBe(0.5m);
        UnitWeightStage.Density([Ml(5, 100), Ml(400, 100)]).ShouldBeNull();
        UnitWeightStage.Density([]).ShouldBeNull();
    }

    [Fact]
    public void Density_EdgesOfTheBoundsAreIncluded()
    {
        UnitWeightStage.Density([Ml(10, 100)]).ShouldBe(0.1m);
        UnitWeightStage.Density([Ml(300, 100)]).ShouldBe(3m);
        UnitWeightStage.Density([Ml(9.9m, 100)]).ShouldBeNull();
        UnitWeightStage.Density([Ml(300.1m, 100)]).ShouldBeNull();
    }

    [Fact]
    public void Density_PrefersRealVolumesOverSpoons_AndSkipsPortionsWithoutVolume()
    {
        var spoon = Ml(90, 100, Unit.Tablespoon);
        UnitWeightStage.Density([Ml(50, 100), spoon]).ShouldBe(0.5m);
        UnitWeightStage.Density([spoon]).ShouldBe(0.9m);
        UnitWeightStage.Density([Portion("p", Unit.Piece, 1, 120)]).ShouldBeNull();
    }

    [Fact]
    public void PickPortion_PrefersTheMediumOne_ElseTheMiddleByWeight()
    {
        var small = Portion("KPL_S", Unit.Piece, 1, 100);
        var medium = Portion("KPL_M", Unit.Piece, 1, 150);
        var large = Portion("KPL_L", Unit.Piece, 1, 200);
        UnitWeightStage.PickPortion([large, small, medium], Unit.Piece).ShouldBe(medium);
        UnitWeightStage.PickPortion([Portion("medium apple", Unit.Piece, 1, 180), small], Unit.Piece)!.GramWeight.ShouldBe(180m);

        var a = Portion("a", Unit.Piece, 1, 100);
        var b = Portion("b", Unit.Piece, 1, 150);
        var c = Portion("c", Unit.Piece, 1, 300);
        UnitWeightStage.PickPortion([c, a, b], Unit.Piece).ShouldBe(b);
        UnitWeightStage.PickPortion([a, b], Unit.Teaspoon).ShouldBeNull();
        UnitWeightStage.PickPortion([Portion("x", Unit.Piece, 0, 100), Portion("y", Unit.Piece, 1, 0)], Unit.Piece).ShouldBeNull();
    }
}

/// <summary>derive-unit-weights against a throwaway database.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class UnitWeightStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<UnitWeightSummary> RunAsync(bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        return await UnitWeightStage.RunAsync(db, 1000, dryRun, Token);
    }

    private async Task<(Guid ProductId, Guid FoodId)> SeedAsync(
        string external,
        string? en,
        FoodPortion[] portions,
        NutritionMatchStatus status = NutritionMatchStatus.Suggested,
        string? bg = null,
        Action<Product>? tune = null)
    {
        await using var db = database.CreateDbContext();
        var sources = await db.NutritionSources.ToDictionaryAsync(s => s.Code, Token);
        if (sources.Count == 0)
        {
            sources = await SourcesAsync(db, Token);
        }

        var food = Food(sources["fineli"], external, en: en ?? "Food " + external, portions: portions);
        var product = Product(external, bg: bg, en: en);
        tune?.Invoke(product);
        db.FoodNutrition.Add(food);
        db.Products.Add(product);
        await db.SaveChangesAsync(Token);
        db.ProductNutritionProfiles.Add(Profile(product.Id, food.Id, status));
        await db.SaveChangesAsync(Token);
        return (product.Id, food.Id);
    }

    private async Task<List<ProductUnitWeight>> WeightsAsync(Guid productId)
    {
        await using var db = database.CreateDbContext();
        return await db.ProductUnitWeights.AsNoTracking().Where(w => w.ProductId == productId).ToListAsync(Token);
    }

    [Fact]
    public async Task Density_FromPortions_IsSuggestedAsPortion_AndPieceWeightPicksTheMediumOne()
    {
        var (id, _) = await SeedAsync("flour", "Flour",
        [
            Portion("DL", Unit.Millilitre, 1, 55, 100),
            Portion("RKL", Unit.Tablespoon, 1, 8, 15),
            Portion("KPL_S", Unit.Piece, 1, 100),
            Portion("KPL_M", Unit.Piece, 1, 150),
            Portion("KPL_L", Unit.Piece, 1, 220),
        ]);

        var summary = await RunAsync();

        summary.DensityFromPortion.ShouldBe(1);
        await using var db = database.CreateDbContext();
        var profile = await ProfileOfAsync(db, id, Token);
        (profile.DensityGPerMl, profile.DensitySource).ShouldBe((0.55m, DensitySource.Portion));
        var piece = (await WeightsAsync(id)).Single(w => w.Unit == Unit.Piece);
        (piece.GramsPerUnit, piece.Source, piece.Status).ShouldBe((150m, UnitWeightSource.Portion, UnitWeightStatus.Suggested));
        piece.FoodPortionId.ShouldNotBeNull();
    }

    [Fact]
    public async Task AdminDensity_ConfirmedAndAdminWeights_AreKept()
    {
        var (id, _) = await SeedAsync("sugar", "Sugar",
        [
            Portion("DL", Unit.Millilitre, 1, 85, 100),
            Portion("KPL_M", Unit.Piece, 1, 150),
            Portion("RKL", Unit.Tablespoon, 1, 12, 15),
            Portion("TL", Unit.Teaspoon, 1, 4, 5),
        ]);
        await using (var db = database.CreateDbContext())
        {
            await db.ProductNutritionProfiles.Where(p => p.ProductId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DensityGPerMl, 0.7m).SetProperty(p => p.DensitySource, DensitySource.Admin), Token);
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = id, Unit = Unit.Piece, GramsPerUnit = 999m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Confirmed });
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = id, Unit = Unit.Tablespoon, GramsPerUnit = 77m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Suggested });
            await db.SaveChangesAsync(Token);
        }

        var summary = await RunAsync();

        summary.DensityKept.ShouldBe(1);
        summary.UnitWeightsKept.ShouldBe(2);
        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, id, Token)).DensityGPerMl.ShouldBe(0.7m);
        var weights = await WeightsAsync(id);
        weights.Single(w => w.Unit == Unit.Piece).GramsPerUnit.ShouldBe(999m);
        weights.Single(w => w.Unit == Unit.Tablespoon).GramsPerUnit.ShouldBe(77m);
        weights.Single(w => w.Unit == Unit.Teaspoon).Source.ShouldBe(UnitWeightSource.Portion);
    }

    [Theory]
    [InlineData("Water", null, true)]
    [InlineData("Whole milk", null, true)]
    [InlineData("Apple juice", null, true)]
    [InlineData("Wine vinegar", null, true)]
    [InlineData("Chicken stock", null, true)]
    [InlineData("Condensed milk", null, false)]
    [InlineData("Milk powder", null, false)]
    [InlineData("Evaporated milk", null, false)]
    [InlineData("Yoghurt", "Кисело мляко", false)]
    [InlineData("Sour cream", null, false)]
    [InlineData("Olive oil", null, false)]
    [InlineData(null, "Мляко", true)]
    [InlineData(null, "Кондензирано мляко", false)]
    public async Task DefaultDensity_OnlyForTheWaterLikeList_AndNotForThickOrDriedVariants(string? en, string? bg, bool expected)
    {
        var (id, _) = await SeedAsync("w", en, [], bg: bg);

        var summary = await RunAsync();

        await using var db = database.CreateDbContext();
        var profile = await ProfileOfAsync(db, id, Token);
        if (expected)
        {
            (profile.DensityGPerMl, profile.DensitySource).ShouldBe((1.0m, DensitySource.Default));
            summary.DensityDefault.ShouldBe(1);
        }
        else
        {
            (profile.DensityGPerMl, profile.DensitySource).ShouldBe((null, null));
            summary.DensityDefault.ShouldBe(0);
        }
    }

    [Fact]
    public async Task DefaultDensity_DoesNotReplaceAnExistingDensity()
    {
        var (id, _) = await SeedAsync("milk", "Milk", []);
        await using (var db = database.CreateDbContext())
        {
            await db.ProductNutritionProfiles.Where(p => p.ProductId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DensityGPerMl, 1.03m).SetProperty(p => p.DensitySource, DensitySource.Portion), Token);
        }

        await RunAsync();

        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, id, Token)).DensityGPerMl.ShouldBe(1.03m);
    }

    [Fact]
    public async Task ContainerWeights_OnlyFromAReviewedPack_AndOnlyForAUsedUnit()
    {
        var (reviewed, _) = await SeedAsync("tuna", "Tuna", [], tune: p => { p.TypicalPack = Quantity.Of(160, Unit.Gram); p.TypicalPackStatus = ShopHintStatus.Reviewed; });
        var (draft, _) = await SeedAsync("corn", "Corn", [], tune: p => { p.TypicalPack = Quantity.Of(300, Unit.Gram); p.TypicalPackStatus = ShopHintStatus.Draft; });
        var (litres, _) = await SeedAsync("sauce", "Tomato sauce", [], tune: p => { p.TypicalPack = Quantity.Of(500, Unit.Millilitre); p.TypicalPackStatus = ShopHintStatus.Reviewed; });
        var (kilo, _) = await SeedAsync("rice", "Rice", [], tune: p => { p.TypicalPack = Quantity.Of(1, Unit.Kilogram); p.TypicalPackStatus = ShopHintStatus.Reviewed; });
        await using (var db = database.CreateDbContext())
        {
            await UseAsync(db, reviewed, "r1", Token, Unit.Can);
            await UseAsync(db, draft, "r2", Token, Unit.Can);
            await UseAsync(db, litres, "r3", Token, Unit.Can);
            await UseAsync(db, kilo, "r4", Token, Unit.Packet, Unit.Gram);
        }

        var summary = await RunAsync();

        var tuna = (await WeightsAsync(reviewed)).ShouldHaveSingleItem();
        (tuna.Unit, tuna.GramsPerUnit, tuna.Source, tuna.Status, tuna.FoodPortionId).ShouldBe((Unit.Can, 160m, UnitWeightSource.TypicalPack, UnitWeightStatus.Suggested, null));
        (await WeightsAsync(draft)).ShouldBeEmpty();
        (await WeightsAsync(litres)).ShouldBeEmpty();
        var rice = (await WeightsAsync(kilo)).ShouldHaveSingleItem();
        (rice.Unit, rice.GramsPerUnit).ShouldBe((Unit.Packet, 1000m));
        summary.UnitWeightsPack.ShouldBe(2);
    }

    [Fact]
    public async Task ContainerWeight_ForAnUnusedUnit_IsNotWritten()
    {
        var (id, _) = await SeedAsync("beans", "Beans", [], tune: p => { p.TypicalPack = Quantity.Of(400, Unit.Gram); p.TypicalPackStatus = ShopHintStatus.Reviewed; });
        await using (var db = database.CreateDbContext())
        {
            await UseAsync(db, id, "r1", Token, Unit.Gram);
        }

        await RunAsync();

        (await WeightsAsync(id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ProfileRowVersion_ChangesOnlyForANewOrChangedWeight()
    {
        var (id, foodId) = await SeedAsync("apple", "Apple", [Portion("KPL_M", Unit.Piece, 1, 150)]);

        async Task<byte[]> VersionAsync()
        {
            await using var db = database.CreateDbContext();
            return (await ProfileOfAsync(db, id, Token)).RowVersion;
        }

        var seeded = await VersionAsync();
        await RunAsync();
        var created = await VersionAsync();
        created.ShouldNotBe(seeded);

        await RunAsync();
        (await VersionAsync()).ShouldBe(created);

        await using (var db = database.CreateDbContext())
        {
            await db.FoodPortions.Where(p => p.FoodNutritionId == foodId).ExecuteUpdateAsync(s => s.SetProperty(p => p.GramWeight, 160m), Token);
        }

        await RunAsync();
        var changed = await VersionAsync();
        changed.ShouldNotBe(created);
        (await WeightsAsync(id)).Single().GramsPerUnit.ShouldBe(160m);

        await RunAsync();
        (await VersionAsync()).ShouldBe(changed);
    }

    [Fact]
    public async Task DefaultAmountGrams_IsLeftUnchanged()
    {
        var (id, _) = await SeedAsync("oil", "Oil", [Portion("KPL_M", Unit.Piece, 1, 150), Portion("DL", Unit.Millilitre, 1, 92, 100)]);
        var (otherId, _) = await SeedAsync("butter", "Butter", [Portion("KPL_M", Unit.Piece, 1, 10)]);
        await using (var db = database.CreateDbContext())
        {
            await db.ProductNutritionProfiles.Where(p => p.ProductId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DefaultAmountGrams, 25m), Token);
        }

        await RunAsync();
        await RunAsync();

        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, id, Token)).DefaultAmountGrams.ShouldBe(25m);
        (await ProfileOfAsync(check, otherId, Token)).DefaultAmountGrams.ShouldBeNull();
    }

    [Fact]
    public async Task DryRun_WritesNothing_ButCounts()
    {
        var (id, _) = await SeedAsync("pear", "Pear", [Portion("KPL_M", Unit.Piece, 1, 150), Portion("DL", Unit.Millilitre, 1, 55, 100)]);
        await using var before = database.CreateDbContext();
        var version = (await ProfileOfAsync(before, id, Token)).RowVersion;

        var summary = await RunAsync(dryRun: true);

        summary.UnitWeightsPortion.ShouldBe(1);
        summary.DensityFromPortion.ShouldBe(1);
        (await WeightsAsync(id)).ShouldBeEmpty();
        await using var after = database.CreateDbContext();
        (await ProfileOfAsync(after, id, Token)).RowVersion.ShouldBe(version);
    }

    [Fact]
    public async Task AnUnmatchedOrNoMatchProduct_GetsNoPortionData()
    {
        var (id, _) = await SeedAsync("nomatch", "Nomatch", [Portion("KPL_M", Unit.Piece, 1, 150)], status: NutritionMatchStatus.NoMatch);

        await RunAsync();

        (await WeightsAsync(id)).ShouldBeEmpty();
    }
}

public sealed class UnitWeightDonorFilterTests
{
    private static IndexedFood Donor(string name, FoodState state = FoodState.Raw) =>
        new(Guid.NewGuid(), "usda-sr", "1", state, false, 100m, null, null, null, name, null, null);

    private static HashSet<string> Tokens(string name) => NutritionFoodIndex.Tokens(Language.En, name).ToHashSet(StringComparer.Ordinal);

    [Theory]
    [InlineData("Garlic, raw", "Garlic", true)]
    [InlineData("Spices, cinnamon, ground", "Cinnamon", true)]
    [InlineData("Milk, whole", "Milk", true)]
    [InlineData("Oil, walnut", "Walnut", false)]
    [InlineData("Tofu yogurt", "Yogurt", false)]
    [InlineData("Cucumber, pickled", "Cucumber", false)]
    [InlineData("Garlic, cooked", "Garlic", false)]
    [InlineData("Beef, roasted", "Beef", false)]
    public void DonorAllowed_AcceptsPlainFoods_AndRejectsProcessedOnes(string foodName, string product, bool expected) =>
        UnitWeightStage.DonorAllowed(Donor(foodName), Tokens(product)).ShouldBe(expected);

    [Fact]
    public void DonorAllowed_ACookedDonor_IsAllowedWhenTheProductSaysCooked() =>
        UnitWeightStage.DonorAllowed(Donor("Rice, white, cooked", FoodState.Cooked), Tokens("Cooked rice")).ShouldBeTrue();
}

/// <summary>derive-unit-weights with USDA donors against a throwaway database.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class UnitWeightDonorTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Dictionary<string, NutritionSource>> SourcesAsync()
    {
        await using var db = database.CreateDbContext();
        var sources = await NutritionTestSeed.SourcesAsync(db, Token);
        foreach (var code in new[] { "usda-foundation", "usda-fndds" })
        {
            var s = new NutritionSource { Code = code, Name = code, AttributionText = code, ImportedAt = Now };
            db.NutritionSources.Add(s);
            sources[code] = s;
        }

        await db.SaveChangesAsync(Token);
        return sources;
    }

    private async Task AddFoodAsync(NutritionSource source, string id, string en, params FoodPortion[] portions)
    {
        await using var db = database.CreateDbContext();
        db.FoodNutrition.Add(Food(source, id, en: en, portions: portions));
        await db.SaveChangesAsync(Token);
    }

    /// <summary>A product matched (Suggested) to a Fineli food of the same name, used in recipes with the given units.</summary>
    private async Task<Guid> ProductAsync(NutritionSource fineli, string name, FoodPortion[] ownPortions, Unit[] used, Action<ProductNutritionProfile>? tune = null)
    {
        await using var db = database.CreateDbContext();
        var food = Food(fineli, "f-" + name, en: name, portions: ownPortions);
        var product = Product("p-" + name, en: name);
        db.FoodNutrition.Add(food);
        db.Products.Add(product);
        await db.SaveChangesAsync(Token);
        var profile = Profile(product.Id, food.Id, NutritionMatchStatus.Suggested);
        tune?.Invoke(profile);
        db.ProductNutritionProfiles.Add(profile);
        await db.SaveChangesAsync(Token);
        if (used.Length > 0)
        {
            await UseAsync(db, product.Id, "r-" + name, Token, used);
        }

        return product.Id;
    }

    private async Task<UnitWeightSummary> RunAsync(bool dryRun = false, bool noDonor = false)
    {
        await using var db = database.CreateDbContext();
        return await UnitWeightStage.RunAsync(db, 1000, dryRun, Token, noDonor);
    }

    private async Task<List<ProductUnitWeight>> WeightsAsync(Guid productId)
    {
        await using var db = database.CreateDbContext();
        return await db.ProductUnitWeights.AsNoTracking().Where(w => w.ProductId == productId).ToListAsync(Token);
    }

    private async Task<Guid> PortionIdAsync(string foodId, Unit unit)
    {
        await using var db = database.CreateDbContext();
        return await (from p in db.FoodPortions join f in db.FoodNutrition on p.FoodNutritionId equals f.Id where f.SourceFoodId == foodId && p.Unit == unit select p.Id).SingleAsync(Token);
    }

    [Fact]
    public async Task Donor_Priority_OwnPortionFirst_ThenSrFoundationFndds_AndTheStoredRowPointsAtTheDonorPortion()
    {
        var s = await SourcesAsync();
        // SR and Foundation both have garlic cloves: SR wins. The matched Fineli food has none.
        await AddFoodAsync(s["usda-foundation"], "fd-garlic", "Garlic, raw", Portion("1 clove", Unit.Clove, 1, 5));
        await AddFoodAsync(s["usda-sr"], "sr-garlic", "Garlic, raw", Portion("1 clove", Unit.Clove, 1, 3), Portion("1 head", Unit.Head, 1, 45));
        // FNDDS only: used when SR and Foundation have nothing.
        await AddFoodAsync(s["usda-fndds"], "fn-basil", "Basil, raw", Portion("5 leaves", Unit.Leaf, 5, 2.5m));
        // The matched food's own piece beats a donor's.
        await AddFoodAsync(s["usda-sr"], "sr-lemon", "Lemon, raw", Portion("1 medium", Unit.Piece, 1, 58));
        var garlic = await ProductAsync(s["fineli"], "Garlic", [], [Unit.Clove, Unit.Head]);
        var basil = await ProductAsync(s["fineli"], "Basil", [], [Unit.Leaf]);
        var lemon = await ProductAsync(s["fineli"], "Lemon", [Portion("KPL_M", Unit.Piece, 1, 100)], [Unit.Piece]);

        var summary = await RunAsync();

        var g = await WeightsAsync(garlic);
        var clove = g.Single(w => w.Unit == Unit.Clove);
        (clove.GramsPerUnit, clove.Source, clove.Status).ShouldBe((3m, UnitWeightSource.Portion, UnitWeightStatus.Suggested));
        clove.FoodPortionId.ShouldBe(await PortionIdAsync("sr-garlic", Unit.Clove));
        var head = g.Single(w => w.Unit == Unit.Head);
        (head.GramsPerUnit, head.FoodPortionId).ShouldBe((45m, await PortionIdAsync("sr-garlic", Unit.Head))); // a real head beats the fallback
        (await WeightsAsync(basil)).Single().GramsPerUnit.ShouldBe(0.5m);
        var piece = (await WeightsAsync(lemon)).Single();
        piece.GramsPerUnit.ShouldBe(100m);
        piece.FoodPortionId.ShouldNotBe(await PortionIdAsync("sr-lemon", Unit.Piece));
        summary.Rows.Single(r => r.Product == "Garlic" && r.Unit == "Clove").Origin.ShouldBe("Donor");
        summary.Rows.Single(r => r.Product == "Lemon").Origin.ShouldBe("MatchedFood");
    }

    [Fact]
    public async Task HeadRule_GarlicLikeStaysMissing_OnionLikeFallsBackToThePiece()
    {
        var s = await SourcesAsync();
        // A clove portion on the matched food (garlic-like) and one only on the donor.
        await AddFoodAsync(s["usda-sr"], "sr-garlic", "Garlic, raw", Portion("1 clove", Unit.Clove, 1, 3));
        await AddFoodAsync(s["usda-sr"], "sr-onion", "Onions, raw", Portion("1 medium", Unit.Piece, 1, 110));
        var ownClove = await ProductAsync(s["fineli"], "Wild garlic", [Portion("clove", Unit.Clove, 1, 2), Portion("KPL_M", Unit.Piece, 1, 20)], [Unit.Head]);
        var donorClove = await ProductAsync(s["fineli"], "Garlic", [Portion("KPL_M", Unit.Piece, 1, 25)], [Unit.Head]);
        var onion = await ProductAsync(s["fineli"], "Onion", [Portion("KPL_M", Unit.Piece, 1, 120)], [Unit.Head]);

        var summary = await RunAsync();

        (await WeightsAsync(ownClove)).Where(w => w.Unit == Unit.Head).ShouldBeEmpty();
        (await WeightsAsync(donorClove)).Where(w => w.Unit == Unit.Head).ShouldBeEmpty();
        var head = (await WeightsAsync(onion)).Single(w => w.Unit == Unit.Head);
        head.GramsPerUnit.ShouldBe(120m);
        summary.Rows.Single(r => r.Product == "Onion" && r.Unit == "Head").Origin.ShouldBe("PieceFallback");
        summary.Rows.Single(r => r.Product == "Garlic" && r.Unit == "Head").Origin.ShouldBe("Missing");
    }

    [Fact]
    public async Task Protection_ConfirmedAndAdminWeightsAndAdminDensitySurvive_ButADonorDensityReplacesADefault()
    {
        var s = await SourcesAsync();
        await AddFoodAsync(s["usda-sr"], "sr-basil", "Basil, raw", Portion("5 leaves", Unit.Leaf, 5, 2.5m));
        await AddFoodAsync(s["usda-sr"], "sr-honey", "Honey", Portion("1 cup", Unit.Millilitre, 1, 336, 240));
        await AddFoodAsync(s["usda-sr"], "sr-milk", "Milk, whole", Portion("1 cup", Unit.Millilitre, 1, 244, 240));
        var basil = await ProductAsync(s["fineli"], "Basil", [], [Unit.Leaf]);
        var honey = await ProductAsync(s["fineli"], "Honey", [], [], p => (p.DensityGPerMl, p.DensitySource) = (0.7m, DensitySource.Admin));
        var milk = await ProductAsync(s["fineli"], "Milk", [], [], p => (p.DensityGPerMl, p.DensitySource) = (1.0m, DensitySource.Default));
        await using (var db = database.CreateDbContext())
        {
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = basil, Unit = Unit.Leaf, GramsPerUnit = 9m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Confirmed });
            await db.SaveChangesAsync(Token);
        }

        var summary = await RunAsync();

        (await WeightsAsync(basil)).Single().GramsPerUnit.ShouldBe(9m);
        summary.UnitWeightsKept.ShouldBe(1);
        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, honey, Token)).DensityGPerMl.ShouldBe(0.7m);
        var m = await ProfileOfAsync(check, milk, Token);
        (m.DensityGPerMl, m.DensitySource).ShouldBe((1.017m, DensitySource.Portion));
        summary.DensityFromDonor.ShouldBe(1);
    }

    [Fact]
    public async Task NoDonor_KeepsTheOldRule_AndDryRunWritesNothing_AndTheReportListsMissingRows()
    {
        var s = await SourcesAsync();
        await AddFoodAsync(s["usda-sr"], "sr-garlic", "Garlic, raw", Portion("1 clove", Unit.Clove, 1, 3));
        await AddFoodAsync(s["usda-sr"], "sr-thyme", "Thyme, fresh", Portion("1 sprig", Unit.Sprig, 1, 1));
        var garlic = await ProductAsync(s["fineli"], "Garlic", [Portion("KPL_M", Unit.Piece, 1, 25)], [Unit.Clove, Unit.Piece]);
        var thyme = await ProductAsync(s["fineli"], "Thyme", [], [Unit.Sprig, Unit.Bunch]);

        var dry = await RunAsync(dryRun: true);

        (await WeightsAsync(garlic)).ShouldBeEmpty();
        (await WeightsAsync(thyme)).ShouldBeEmpty();
        dry.UnitWeightsDonor.ShouldBe(2);

        var legacy = await RunAsync(noDonor: true);

        legacy.UnitWeightsDonor.ShouldBe(0);
        legacy.ProductsWithDonor.ShouldBe(0);
        legacy.Rows.ShouldNotContain(r => r.Origin == "Donor");
        (await WeightsAsync(garlic)).Select(w => w.Unit).ShouldBe([Unit.Piece]);
        (await WeightsAsync(thyme)).ShouldBeEmpty();

        using var temp = new TempDirectory();
        var csv = Path.Combine(temp.Path, "report", "unit-weights.csv");
        UnitWeightStage.WriteReport(dry, csv);
        var lines = await File.ReadAllLinesAsync(csv, Token);
        lines[0].ShouldContain("origin");
        lines.ShouldContain(l => l.Contains("\"Bunch\"") && l.Contains("\"Missing\""));
        lines.ShouldContain(l => l.Contains("\"Clove\"") && l.Contains("\"Donor\"") && l.Contains("\"usda-sr\""));
    }
}
