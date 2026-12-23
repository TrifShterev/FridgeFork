using FridgeFork.Api.IntegrationTests.Allergens;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Retailers;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// The nutrition stores against SQL Server: the calculator input snapshot (<see cref="NutritionInputReader"/>), the result
/// store with its capped history, the stale marking and the recalculation queue (<see cref="RecipeNutritionStore"/>), and the
/// account eraser's clearing of the nutrition reviewer id.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class NutritionPersistenceTests(SqlServerFixture database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    // ---------------------------------------------------------------- seeding

    private static Guid Id(string last12) => Guid.Parse($"00000000-0000-0000-0000-{last12}");

    private static async Task<Guid> AddProductAsync(FridgeForkDbContext db, string key, Quantity? pack = null, ShopHintStatus? packStatus = null)
    {
        var id = await AllergenSeed.AddProductAsync(db, "nut:" + key, key);
        if (pack is not null)
        {
            var product = await db.Products.SingleAsync(p => p.Id == id, Token);
            product.TypicalPack = pack;
            product.TypicalPackStatus = packStatus;
            await db.SaveChangesAsync(Token);
        }

        return id;
    }

    private static async Task<Guid> AddRecipeAsync(
        FridgeForkDbContext db,
        string slug,
        Guid? id = null,
        int servings = 4,
        int? finalWeight = null,
        DateTime? deletedAt = null,
        params (Guid Product, Quantity Quantity, bool Optional)[] lines)
    {
        var recipeId = id ?? Guid.NewGuid();
        db.Recipes.Add(new Recipe
        {
            Id = recipeId,
            Slug = slug,
            Minutes = 10,
            BaseServings = servings,
            FinalWeightGrams = finalWeight,
            Difficulty = Difficulty.Easy,
            Course = Course.Main,
            Cuisine = "italian",
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            ContentSource = ContentSource.Gotvach,
            CreatedAt = T0,
            UpdatedAt = T0,
            DeletedAt = deletedAt,
            Ingredients =
            [
                .. lines.Select((l, i) => new RecipeIngredient
                {
                    RecipeId = recipeId,
                    Position = i + 1,
                    ProductId = l.Product,
                    Quantity = l.Quantity,
                    IsOptional = l.Optional,
                }),
            ],
        });
        await db.SaveChangesAsync(Token);
        return recipeId;
    }

    private static async Task<FoodNutrition> AddFoodAsync(FridgeForkDbContext db, string sourceCode = "fineli")
    {
        var source = await db.NutritionSources.FirstOrDefaultAsync(s => s.Code == sourceCode, Token);
        if (source is null)
        {
            source = new NutritionSource { Code = sourceCode, Name = sourceCode, AttributionText = sourceCode, ImportedAt = T0 };
            db.NutritionSources.Add(source);
        }

        var food = new FoodNutrition
        {
            Source = source,
            SourceFoodId = Guid.NewGuid().ToString("N")[..12],
            State = FoodState.Raw,
            IsDish = true,
            IsEnergyFlagged = true,
            IsRetired = true,
            EnergyKcal = 342m,
            ProteinG = 10m,
            CarbohydrateG = 72m,
            FatG = 1m,
            FibreG = 3m,
            SugarsG = null,
            SaltG = 0.01m,
            ImportedAt = T0,
            UpdatedAt = T0,
            Portions =
            [
                new FoodPortion { Description = "DL", Unit = Unit.Millilitre, Amount = 100m, GramWeight = 55m, MillilitreVolume = 100m },
                new FoodPortion { Description = "KPL_M", Unit = Unit.Piece, Amount = 1m, GramWeight = 60m },
            ],
        };
        db.FoodNutrition.Add(food);
        await db.SaveChangesAsync(Token);
        return food;
    }

    private static RecipeNutritionWrite Write(
        Guid recipeId,
        decimal? energy = 500m,
        NutritionStatus status = NutritionStatus.High,
        byte hashSeed = 1,
        int version = 1,
        DateTime? at = null,
        bool needsReview = false,
        NutritionTrigger trigger = NutritionTrigger.Import) =>
        new(
            recipeId,
            version,
            Enumerable.Repeat(hashSeed, 32).ToArray(),
            status,
            energy is null ? null : new NutrientValues(energy, 10m, 20m, 5m, 2m, 3m, 0.5m),
            4,
            null,
            3,
            3,
            needsReview,
            trigger,
            at ?? T0);

    private async Task<FridgeForkDbContext> FreshAsync()
    {
        await database.ResetAsync(Token);
        return database.CreateDbContext();
    }

    // ---------------------------------------------------------------- NutritionInputReader

    [Fact]
    public async Task Reader_EmptyInput_ReturnsAnEmptyBatch()
    {
        await using var db = await FreshAsync();

        var batch = await new NutritionInputReader(db).ReadAsync([], Token);

        batch.Recipes.ShouldBeEmpty();
        batch.Products.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reader_AnUnknownRecipeId_IsAbsent_AndKnownOnesAreReadWithTheirLines()
    {
        await using var db = await FreshAsync();
        var flour = await AddProductAsync(db, "flour");
        var egg = await AddProductAsync(db, "egg");
        var recipe = await AddRecipeAsync(
            db,
            "reader-lines",
            servings: 6,
            finalWeight: 750,
            lines:
            [
                (flour, Quantity.Of(2m, Unit.TeaCup), false),
                (egg, Quantity.Range(2m, 3m, Unit.Piece), false),
                (flour, Quantity.Of(2m, Unit.Tablespoon), true),
            ]);

        await using var read = database.CreateDbContext();
        var batch = await new NutritionInputReader(read).ReadAsync([recipe, Guid.NewGuid()], Token);

        var input = batch.Recipes.ShouldHaveSingleItem();
        input.RecipeId.ShouldBe(recipe);
        input.BaseServings.ShouldBe(6);
        input.FinalWeightGrams.ShouldBe(750);
        input.Lines.Select(l => (l.Position, l.ProductId, l.IsOptional)).ShouldBe([(1, flour, false), (2, egg, false), (3, flour, true)]);
        input.Lines[0].Quantity.ShouldBe(Quantity.Of(2m, Unit.TeaCup));
        input.Lines[1].Quantity.ShouldBe(Quantity.Range(2m, 3m, Unit.Piece));
        batch.Products.Keys.ShouldBe([flour, egg], ignoreOrder: true);
    }

    [Fact]
    public async Task Reader_ASoftDeletedRecipe_IsIncluded()
    {
        await using var db = await FreshAsync();
        var flour = await AddProductAsync(db, "flour");
        var live = await AddRecipeAsync(db, "live", lines: [(flour, Quantity.Of(100m, Unit.Gram), false)]);
        var gone = await AddRecipeAsync(db, "gone", deletedAt: T0.AddDays(1), lines: [(flour, Quantity.Of(100m, Unit.Gram), false)]);

        await using var read = database.CreateDbContext();
        var batch = await new NutritionInputReader(read).ReadAsync([live, gone], Token);

        batch.Recipes.Select(r => r.RecipeId).ShouldBe([live, gone], ignoreOrder: true);
    }

    [Fact]
    public async Task Reader_ARecipeWithoutLines_HasNoLines_AndNoProducts()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "empty");

        await using var read = database.CreateDbContext();
        var batch = await new NutritionInputReader(read).ReadAsync([recipe], Token);

        batch.Recipes.ShouldHaveSingleItem().Lines.ShouldBeEmpty();
        batch.Products.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reader_AProductWithoutAProfile_IsUnprofiled_AndKeepsItsReviewedPackOnly()
    {
        await using var db = await FreshAsync();
        var reviewed = await AddProductAsync(db, "reviewed-pack", Quantity.Of(400m, Unit.Gram), ShopHintStatus.Reviewed);
        var draft = await AddProductAsync(db, "draft-pack", Quantity.Of(500m, Unit.Gram), ShopHintStatus.Draft);
        var noPack = await AddProductAsync(db, "no-pack");
        var unknownStatus = await AddProductAsync(db, "pack-without-status", Quantity.Of(250m, Unit.Gram), null);
        var recipe = await AddRecipeAsync(
            db,
            "packs",
            lines:
            [
                (reviewed, Quantity.Of(1m, Unit.Can), false),
                (draft, Quantity.Of(1m, Unit.Can), false),
                (noPack, Quantity.Of(1m, Unit.Can), false),
                (unknownStatus, Quantity.Of(1m, Unit.Can), false),
            ]);

        await using var read = database.CreateDbContext();
        var products = (await new NutritionInputReader(read).ReadAsync([recipe], Token)).Products;

        products.Count.ShouldBe(4);
        products[reviewed].ReviewedTypicalPack.ShouldBe(Quantity.Of(400m, Unit.Gram));
        products[draft].ReviewedTypicalPack.ShouldBeNull();
        products[noPack].ReviewedTypicalPack.ShouldBeNull();
        products[unknownStatus].ReviewedTypicalPack.ShouldBeNull();
        foreach (var p in products.Values)
        {
            p.MatchStatus.ShouldBe(NutritionMatchStatus.Unmatched);
            p.Food.ShouldBeNull();
            p.IsNegligible.ShouldBeFalse();
            p.ProfileUpdatedAt.ShouldBeNull();
            p.UnitWeights.ShouldBeEmpty();
            p.DefaultAmountGrams.ShouldBeNull();
            p.PortionGramsPerServing.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Reader_JoinsTheBgAndEnNotes_WithABar_NullWhenEmpty_AndOnlyEnWhenOnlyEnIsSet()
    {
        await using var db = await FreshAsync();
        var oil = await AddProductAsync(db, "oil");
        var recipe = await AddRecipeAsync(
            db,
            "notes",
            lines:
            [
                (oil, Quantity.Of(1m, Unit.Litre), false),
                (oil, Quantity.Of(1m, Unit.Litre), false),
                (oil, Quantity.Of(1m, Unit.Litre), false),
                (oil, Quantity.Of(1m, Unit.Litre), false),
            ]);
        var ingredients = await db.RecipeIngredients.Where(i => i.RecipeId == recipe).ToDictionaryAsync(i => i.Position, i => i.Id, Token);
        db.RecipeIngredientTranslations.AddRange(
            new RecipeIngredientTranslation { RecipeIngredientId = ingredients[1], Lang = Language.Bg, Note = "за пържене" },
            new RecipeIngredientTranslation { RecipeIngredientId = ingredients[1], Lang = Language.En, Note = "for frying" },
            new RecipeIngredientTranslation { RecipeIngredientId = ingredients[2], Lang = Language.En, Note = "for frying" },
            new RecipeIngredientTranslation { RecipeIngredientId = ingredients[3], Lang = Language.Bg, Note = "  " },
            new RecipeIngredientTranslation { RecipeIngredientId = ingredients[3], Lang = Language.En, Note = "" });
        await db.SaveChangesAsync(Token);

        await using var read = database.CreateDbContext();
        var lines = (await new NutritionInputReader(read).ReadAsync([recipe], Token)).Recipes.Single().Lines.OrderBy(l => l.Position).ToList();

        lines[0].Note.ShouldBe("за пържене | for frying");
        lines[1].Note.ShouldBe("for frying");
        lines[2].Note.ShouldBeNull();
        lines[3].Note.ShouldBeNull();
    }

    [Fact]
    public async Task Reader_AProfiledProduct_CarriesItsFood_Portions_UnitWeights_AndDensity()
    {
        await using var db = await FreshAsync();
        var food = await AddFoodAsync(db, "usda-sr");
        var flour = await AddProductAsync(db, "flour", Quantity.Of(1m, Unit.Kilogram), ShopHintStatus.Reviewed);
        var profileUpdated = T0.AddHours(3);
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile
        {
            ProductId = flour,
            FoodNutritionId = food.Id,
            MatchStatus = NutritionMatchStatus.Confirmed,
            IsNegligible = true,
            DensityGPerMl = 0.55m,
            DensitySource = DensitySource.Admin,
            DefaultAmountGrams = 12.5m,
            PortionGramsPerServing = 175m,
            UpdatedAt = profileUpdated,
        });
        db.ProductUnitWeights.AddRange(
            new ProductUnitWeight { ProductId = flour, Unit = Unit.Piece, GramsPerUnit = 61.5m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Confirmed },
            new ProductUnitWeight { ProductId = flour, Unit = Unit.Clove, GramsPerUnit = 4m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Suggested });
        await db.SaveChangesAsync(Token);
        var recipe = await AddRecipeAsync(db, "profiled", lines: [(flour, Quantity.Of(1m, Unit.Piece), false)]);

        await using var read = database.CreateDbContext();
        var product = (await new NutritionInputReader(read).ReadAsync([recipe], Token)).Products[flour];

        product.MatchStatus.ShouldBe(NutritionMatchStatus.Confirmed);
        product.IsNegligible.ShouldBeTrue();
        product.DensityGPerMl.ShouldBe(0.55m);
        product.DensitySource.ShouldBe(DensitySource.Admin);
        product.ProfileUpdatedAt.ShouldBe(profileUpdated);
        product.DefaultAmountGrams.ShouldBe(12.5m);
        product.PortionGramsPerServing.ShouldBe(175m);
        product.ReviewedTypicalPack.ShouldBe(Quantity.Of(1m, Unit.Kilogram));
        product.UnitWeights.OrderBy(w => w.Unit).ShouldBe(
        [
            new NutritionUnitWeightInput(Unit.Piece, 61.5m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed),
            new NutritionUnitWeightInput(Unit.Clove, 4m, UnitWeightSource.Portion, UnitWeightStatus.Suggested),
        ]);

        var f = product.Food.ShouldNotBeNull();
        f.FoodId.ShouldBe(food.Id);
        f.SourceCode.ShouldBe("usda-sr");
        f.IsDish.ShouldBeTrue(); // the reader passes every flag through; the calculator applies the rules
        f.IsEnergyFlagged.ShouldBeTrue();
        f.IsRetired.ShouldBeTrue();
        f.Per100G.ShouldBe(new NutrientValues(342m, 10m, 72m, 1m, 3m, null, 0.01m));
        f.Portions.OrderBy(p => p.Description).ShouldBe(
        [
            new NutritionPortionInput("DL", Unit.Millilitre, 100m, 55m, 100m),
            new NutritionPortionInput("KPL_M", Unit.Piece, 1m, 60m, null),
        ]);
    }

    [Fact]
    public async Task Reader_AProfileWithoutAFood_HasNoFood_AndTheStoredStatus()
    {
        await using var db = await FreshAsync();
        var salt = await AddProductAsync(db, "salt");
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile { ProductId = salt, MatchStatus = NutritionMatchStatus.NoMatch, IsNegligible = true, UpdatedAt = T0 });
        await db.SaveChangesAsync(Token);
        var recipe = await AddRecipeAsync(db, "salty", lines: [(salt, Quantity.ToTaste, false)]);

        await using var read = database.CreateDbContext();
        var product = (await new NutritionInputReader(read).ReadAsync([recipe], Token)).Products[salt];

        product.Food.ShouldBeNull();
        product.MatchStatus.ShouldBe(NutritionMatchStatus.NoMatch);
        product.IsNegligible.ShouldBeTrue();
    }

    [Fact]
    public async Task Reader_TheSnapshot_FeedsTheCalculator_EndToEnd()
    {
        await using var db = await FreshAsync();
        var food = await AddFoodAsync(db);
        food.IsDish = false;
        food.IsEnergyFlagged = false;
        food.IsRetired = false;
        var flour = await AddProductAsync(db, "flour");
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile { ProductId = flour, FoodNutritionId = food.Id, MatchStatus = NutritionMatchStatus.Confirmed, UpdatedAt = T0 });
        await db.SaveChangesAsync(Token);
        var recipe = await AddRecipeAsync(db, "calc", lines: [(flour, Quantity.Of(2m, Unit.TeaCup), false)]);

        await using var read = database.CreateDbContext();
        var batch = await new NutritionInputReader(read).ReadAsync([recipe], Token);
        var result = NutritionCalculator.Calculate(batch.Recipes.Single(), batch.Products);

        // 2 teacups = 400 ml; DL portion 55 g per 100 ml -> 220 g; 220 / 100 * 342 kcal.
        result.Status.ShouldBe(NutritionStatus.High);
        result.Total!.EnergyKcal.ShouldBe(752.4m);
        result.SourceCodes.ShouldBe(["fineli"]);
    }

    // ---------------------------------------------------------------- RecipeNutritionStore.UpsertAsync

    [Fact]
    public async Task Upsert_ANewRow_IsInserted_WithOneHistoryRow()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "new-row");

        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 500m, NutritionStatus.High, trigger: NutritionTrigger.Edit, at: T0.AddMinutes(5))], Token);

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
        row.EnergyKcal.ShouldBe(500m);
        row.ProteinG.ShouldBe(10m);
        row.SaltG.ShouldBe(0.5m);
        row.Status.ShouldBe(NutritionStatus.High);
        row.CalcVersion.ShouldBe(1);
        row.InputHash.ShouldBe(Enumerable.Repeat((byte)1, 32).ToArray());
        row.BaseServings.ShouldBe(4);
        row.LinesTotal.ShouldBe(3);
        row.IsStale.ShouldBeFalse();
        row.CalculatedAt.ShouldBe(T0.AddMinutes(5));
        var history = await read.RecipeNutritionHistory.AsNoTracking().SingleAsync(h => h.RecipeId == recipe, Token);
        history.Status.ShouldBe(NutritionStatus.High);
        history.EnergyKcal.ShouldBe(500m);
        history.Trigger.ShouldBe(NutritionTrigger.Edit);
        history.CalcVersion.ShouldBe(1);
        history.CalculatedAt.ShouldBe(T0.AddMinutes(5));
    }

    [Fact]
    public async Task Upsert_AnUnavailableResult_StoresNullValues()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "unavailable");

        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, null, NutritionStatus.Unavailable)], Token);

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
        row.Status.ShouldBe(NutritionStatus.Unavailable);
        new[] { row.EnergyKcal, row.ProteinG, row.CarbohydrateG, row.FatG, row.FibreG, row.SugarsG, row.SaltG }.ShouldAllBe(v => v == null);
    }

    [Fact]
    public async Task Upsert_SameVersionAndHash_ClearsIsStale_AndOtherwiseOnlyWritesTheReviewFlags()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "same-hash");
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 500m)], Token);
        await using (var mark = database.CreateDbContext())
        {
            (await mark.RecipeNutrition.Where(n => n.RecipeId == recipe).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true), Token)).ShouldBe(1);
        }

        // Same version and hash, but different values and trigger: only IsStale and the columns derived from the inputs may change.
        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(recipe, 999m, NutritionStatus.Low, at: T0.AddDays(1), needsReview: true) with { ReviewRules = RecipeReviewRules.DominantLine }], Token);
        }

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
        row.IsStale.ShouldBeFalse();
        row.EnergyKcal.ShouldBe(500m);
        row.Status.ShouldBe(NutritionStatus.High);
        row.ReviewRules.ShouldBe(RecipeReviewRules.DominantLine);
        row.NeedsReview.ShouldBeTrue();
        row.CalculatedAt.ShouldBe(T0);
        (await read.RecipeNutritionHistory.CountAsync(h => h.RecipeId == recipe, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task Upsert_ANewHash_WithTheSameEnergyAndStatus_UpdatesTheRow_WithoutHistory()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "hash-only");
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 500m, hashSeed: 1)], Token);

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(recipe, 500m, hashSeed: 2, needsReview: true, at: T0.AddHours(1))], Token);
        }

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
        row.InputHash.ShouldBe(Enumerable.Repeat((byte)2, 32).ToArray());
        row.NeedsReview.ShouldBeTrue();
        row.CalculatedAt.ShouldBe(T0.AddHours(1));
        (await read.RecipeNutritionHistory.CountAsync(h => h.RecipeId == recipe, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task Upsert_ANewVersion_WithTheSameHash_IsAChange()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "new-version");
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 500m, version: 1)], Token);

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(recipe, 520m, version: 2, at: T0.AddHours(1))], Token);
        }

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
        row.CalcVersion.ShouldBe(2);
        row.EnergyKcal.ShouldBe(520m);
        (await read.RecipeNutritionHistory.CountAsync(h => h.RecipeId == recipe, Token)).ShouldBe(2);
    }

    [Theory]
    [InlineData(600, NutritionStatus.High)] // energy changes
    [InlineData(500, NutritionStatus.Medium)] // status changes
    [InlineData(600, NutritionStatus.Low)] // both
    public async Task Upsert_AnEnergyOrStatusChange_AddsAHistoryRow(int energy, NutritionStatus status)
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "changed");
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 500m, NutritionStatus.High, hashSeed: 1, at: T0)], Token);

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(recipe, energy, status, hashSeed: 2, at: T0.AddHours(1), trigger: NutritionTrigger.Mapping)], Token);
        }

        await using var read = database.CreateDbContext();
        var history = await read.RecipeNutritionHistory.AsNoTracking().Where(h => h.RecipeId == recipe).OrderBy(h => h.CalculatedAt).ToListAsync(Token);
        history.Count.ShouldBe(2);
        history[1].EnergyKcal.ShouldBe(energy);
        history[1].Status.ShouldBe(status);
        history[1].Trigger.ShouldBe(NutritionTrigger.Mapping);
        (await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token)).Status.ShouldBe(status);
    }

    [Fact]
    public async Task Upsert_KeepsOnlyTheTenNewestHistoryRows_PerRecipe()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "history-cap");
        var other = await AddRecipeAsync(db, "history-other");
        await new RecipeNutritionStore(db).UpsertAsync([Write(other, 111m)], Token);

        for (var i = 0; i < 13; i++)
        {
            await using var step = database.CreateDbContext();
            await new RecipeNutritionStore(step).UpsertAsync([Write(recipe, 500m + i, hashSeed: (byte)(i + 1), at: T0.AddMinutes(i))], Token);
        }

        await using var read = database.CreateDbContext();
        var history = await read.RecipeNutritionHistory.AsNoTracking().Where(h => h.RecipeId == recipe).OrderBy(h => h.CalculatedAt).ToListAsync(Token);
        history.Count.ShouldBe(10);
        history.Select(h => h.EnergyKcal).ShouldBe(Enumerable.Range(3, 10).Select(i => (decimal?)(500m + i)));
        (await read.RecipeNutritionHistory.CountAsync(h => h.RecipeId == other, Token)).ShouldBe(1);
        (await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token)).EnergyKcal.ShouldBe(512m);
    }

    [Fact]
    public async Task Upsert_AMissingRecipe_IsSkipped_AndTheRestOfTheBatchIsStored()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "kept");
        var missing = Guid.NewGuid();

        await new RecipeNutritionStore(db).UpsertAsync([Write(missing, 1m), Write(recipe, 2m)], Token);

        await using var read = database.CreateDbContext();
        (await read.RecipeNutrition.AsNoTracking().Select(n => n.RecipeId).ToListAsync(Token)).ShouldBe([recipe]);
        (await read.RecipeNutritionHistory.AsNoTracking().Select(h => h.RecipeId).ToListAsync(Token)).ShouldBe([recipe]);
    }

    [Fact]
    public async Task Upsert_TwoWritesForOneRecipe_TheLastWins_AndAnEmptyBatchIsANoOp()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "dup");

        await new RecipeNutritionStore(db).UpsertAsync([], Token);
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 100m), Write(recipe, 200m, hashSeed: 2)], Token);

        await using var read = database.CreateDbContext();
        (await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token)).EnergyKcal.ShouldBe(200m);
        (await read.RecipeNutritionHistory.CountAsync(h => h.RecipeId == recipe, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task Upsert_ASoftDeletedRecipe_IsStillStored()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "deleted", deletedAt: T0.AddDays(1));

        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 100m)], Token);

        await using var read = database.CreateDbContext();
        (await read.RecipeNutrition.AnyAsync(n => n.RecipeId == recipe, Token)).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- MarkStaleByProductsAsync

    [Fact]
    public async Task MarkStale_FindsRecipesThroughAnyLine_OptionalOnesIncluded_AndCountsOnlyNewlyMarked()
    {
        await using var db = await FreshAsync();
        var p1 = await AddProductAsync(db, "p1");
        var p2 = await AddProductAsync(db, "p2");
        var p3 = await AddProductAsync(db, "p3");
        var r1 = await AddRecipeAsync(db, "r1", lines: [(p1, Quantity.Of(1m, Unit.Gram), false), (p2, Quantity.Of(1m, Unit.Gram), false)]);
        var r2 = await AddRecipeAsync(db, "r2", lines: [(p2, Quantity.Of(1m, Unit.Gram), false)]);
        var r3 = await AddRecipeAsync(db, "r3", lines: [(p3, Quantity.Of(1m, Unit.Gram), false)]);
        var r4 = await AddRecipeAsync(db, "r4", lines: [(p3, Quantity.Of(1m, Unit.Gram), false), (p1, Quantity.Of(1m, Unit.Gram), true)]);
        var r5 = await AddRecipeAsync(db, "r5-no-row", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        await new RecipeNutritionStore(db).UpsertAsync(new[] { r1, r2, r3, r4 }.Select(r => Write(r, 100m)).ToList(), Token);

        await using var mark = database.CreateDbContext();
        var store = new RecipeNutritionStore(mark);
        (await store.MarkStaleByProductsAsync([], Token)).ShouldBe(0);
        (await store.MarkStaleByProductsAsync([p1], Token)).ShouldBe(2); // r1 and r4 (optional line); r5 has no row
        (await store.MarkStaleByProductsAsync([p1], Token)).ShouldBe(0); // already stale
        (await store.MarkStaleByProductsAsync([p1, p2, p2], Token)).ShouldBe(1); // r2 only

        await using var read = database.CreateDbContext();
        var stale = await read.RecipeNutrition.AsNoTracking().Where(n => n.IsStale).Select(n => n.RecipeId).ToListAsync(Token);
        stale.ShouldBe([r1, r2, r4], ignoreOrder: true);
        (await read.RecipeNutrition.AnyAsync(n => n.RecipeId == r5, Token)).ShouldBeFalse();
    }

    private async Task<Guid> StaleRecipeAsync(FridgeForkDbContext db, DateTime staleSince)
    {
        var p1 = await AddProductAsync(db, "p1");
        var r1 = await AddRecipeAsync(db, "r1", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        await new RecipeNutritionStore(db).UpsertAsync([Write(r1, 100m, at: T0)], Token);
        await using var mark = database.CreateDbContext();
        (await new RecipeNutritionStore(mark).MarkStaleByProductsAsync([p1], Token)).ShouldBe(1);
        await using var set = database.CreateDbContext();
        await set.RecipeNutrition.Where(n => n.RecipeId == r1)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.StaleSince, staleSince), Token);
        return r1;
    }

    private async Task<RecipeNutrition> ReadRowAsync(Guid recipeId)
    {
        await using var read = database.CreateDbContext();
        return await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipeId, Token);
    }

    [Theory]
    [InlineData(1)] // same hash
    [InlineData(2)] // changed hash
    public async Task MarkStale_AMarkAfterCalculatedAt_SurvivesTheUpsert(byte hashSeed)
    {
        await using var db = await FreshAsync();
        var r1 = await StaleRecipeAsync(db, T0.AddMinutes(10));

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(r1, 100m + hashSeed, hashSeed: hashSeed, at: T0.AddMinutes(5))], Token);
        }

        var row = await ReadRowAsync(r1);
        row.IsStale.ShouldBeTrue();
        row.StaleSince.ShouldBe(T0.AddMinutes(10));
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 20)]
    [InlineData(1, 10)] // equal: not after, so cleared
    public async Task MarkStale_AMarkNotAfterCalculatedAt_IsCleared(byte hashSeed, int calculatedMinutes)
    {
        await using var db = await FreshAsync();
        var r1 = await StaleRecipeAsync(db, T0.AddMinutes(10));

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(r1, 100m + hashSeed, hashSeed: hashSeed, at: T0.AddMinutes(calculatedMinutes))], Token);
        }

        (await ReadRowAsync(r1)).IsStale.ShouldBeFalse();
    }

    [Fact]
    public async Task MarkStale_ReMarkingAStaleRow_MovesStaleSinceForward_AndIsNotCounted()
    {
        await using var db = await FreshAsync();
        var p1 = await AddProductAsync(db, "p1");
        var r1 = await AddRecipeAsync(db, "r1", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        await new RecipeNutritionStore(db).UpsertAsync([Write(r1, 100m)], Token);
        await using (var first = database.CreateDbContext())
        {
            (await new RecipeNutritionStore(first).MarkStaleByProductsAsync([p1], Token)).ShouldBe(1);
        }

        var before = (await ReadRowAsync(r1)).StaleSince;
        before.ShouldNotBeNull();
        await Task.Delay(50, Token);
        await using (var second = database.CreateDbContext())
        {
            (await new RecipeNutritionStore(second).MarkStaleByProductsAsync([p1], Token)).ShouldBe(0);
        }

        var after = await ReadRowAsync(r1);
        after.IsStale.ShouldBeTrue();
        after.StaleSince.ShouldNotBeNull();
        after.StaleSince.Value.ShouldBeGreaterThan(before.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Upsert_KeepsTheAdminHideColumns(byte hashSeed)
    {
        await using var db = await FreshAsync();
        var p1 = await AddProductAsync(db, "p1");
        var r1 = await AddRecipeAsync(db, "r1", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        await new RecipeNutritionStore(db).UpsertAsync([Write(r1, 100m)], Token);
        var admin = Guid.NewGuid();
        var hiddenAt = T0.AddHours(1);
        await using (var hide = database.CreateDbContext())
        {
            await hide.RecipeNutrition.Where(n => n.RecipeId == r1).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.HiddenByAdmin, true).SetProperty(n => n.HiddenAt, hiddenAt).SetProperty(n => n.HiddenBy, admin), Token);
        }

        await using (var again = database.CreateDbContext())
        {
            await new RecipeNutritionStore(again).UpsertAsync([Write(r1, 200m, hashSeed: hashSeed, at: T0.AddMinutes(30))], Token);
        }

        var row = await ReadRowAsync(r1);
        row.HiddenByAdmin.ShouldBeTrue();
        row.HiddenAt.ShouldBe(hiddenAt);
        row.HiddenBy.ShouldBe(admin);
    }

    // ---------------------------------------------------------------- ReadRecalculationQueueAsync

    [Fact]
    public async Task Queue_ListsStaleRows_ThenOldVersions_ThenRecipesWithoutARow_AndSkipsDeletedOnes()
    {
        await using var db = await FreshAsync();
        var stale1 = await AddRecipeAsync(db, "stale-1", Id("000000000011"));
        var stale2 = await AddRecipeAsync(db, "stale-2", Id("000000000012"));
        var old1 = await AddRecipeAsync(db, "old-1", Id("000000000021"));
        var old2 = await AddRecipeAsync(db, "old-2", Id("000000000022"));
        var current = await AddRecipeAsync(db, "current", Id("000000000031"));
        var fresh1 = await AddRecipeAsync(db, "fresh-1", Id("000000000041"));
        var fresh2 = await AddRecipeAsync(db, "fresh-2", Id("000000000042"));
        await AddRecipeAsync(db, "fresh-deleted", Id("000000000043"), deletedAt: T0.AddDays(1));
        await new RecipeNutritionStore(db).UpsertAsync(
        [
            Write(stale1, 1m, version: 2), Write(stale2, 1m, version: 2),
            Write(old1, 1m, version: 1), Write(old2, 1m, version: 1),
            Write(current, 1m, version: 2),
        ], Token);
        await using (var mark = database.CreateDbContext())
        {
            await mark.RecipeNutrition.Where(n => n.RecipeId == stale1 || n.RecipeId == stale2 || n.RecipeId == old1)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true), Token);
        }

        await using var read = database.CreateDbContext();
        var store = new RecipeNutritionStore(read);

        // old1 is both stale and old: it appears once, in the stale group.
        (await store.ReadRecalculationQueueAsync(2, 100, Token)).ShouldBe([stale1, stale2, old1, old2, fresh1, fresh2]);
        (await store.ReadRecalculationQueueAsync(2, 2, Token)).ShouldBe([stale1, stale2]);
        (await store.ReadRecalculationQueueAsync(2, 4, Token)).ShouldBe([stale1, stale2, old1, old2]);
        (await store.ReadRecalculationQueueAsync(2, 5, Token)).ShouldBe([stale1, stale2, old1, old2, fresh1]);
        // A lower current version has no old rows.
        (await store.ReadRecalculationQueueAsync(1, 100, Token)).ShouldBe([stale1, stale2, old1, fresh1, fresh2]);
        (await store.ReadRecalculationQueueAsync(2, 0, Token)).ShouldBeEmpty();
        (await store.ReadRecalculationQueueAsync(2, -3, Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Queue_IsEmpty_WhenEverythingIsCurrent()
    {
        await using var db = await FreshAsync();
        var recipe = await AddRecipeAsync(db, "current");
        await new RecipeNutritionStore(db).UpsertAsync([Write(recipe, 1m, version: 3)], Token);

        (await new RecipeNutritionStore(db).ReadRecalculationQueueAsync(3, 50, Token)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- UserContentEraser

    [Fact]
    public async Task Eraser_ClearsTheNutritionReviewerId_OnlyForThatUser_AndKeepsTheReview()
    {
        await using var db = await FreshAsync();
        var gone = Guid.NewGuid();
        var other = Guid.NewGuid();
        var food = await AddFoodAsync(db);
        var reviewedByGone = await AddProductAsync(db, "by-gone");
        var reviewedByOther = await AddProductAsync(db, "by-other");
        db.ProductNutritionProfiles.AddRange(
            new ProductNutritionProfile { ProductId = reviewedByGone, FoodNutritionId = food.Id, MatchStatus = NutritionMatchStatus.Confirmed, ReviewedBy = gone, ReviewedAt = T0, UpdatedAt = T0 },
            new ProductNutritionProfile { ProductId = reviewedByOther, FoodNutritionId = food.Id, MatchStatus = NutritionMatchStatus.Confirmed, ReviewedBy = other, ReviewedAt = T0, UpdatedAt = T0 });
        await db.SaveChangesAsync(Token);

        await using (var erase = database.CreateDbContext())
        {
            await new UserContentEraser(erase).EraseUserContentAsync(gone, Token);
        }

        await using var read = database.CreateDbContext();
        var g = await read.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == reviewedByGone, Token);
        var o = await read.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == reviewedByOther, Token);
        g.ReviewedBy.ShouldBeNull();
        g.MatchStatus.ShouldBe(NutritionMatchStatus.Confirmed);
        g.FoodNutritionId.ShouldBe(food.Id);
        g.ReviewedAt.ShouldBe(T0);
        o.ReviewedBy.ShouldBe(other);
    }

    [Fact]
    public async Task Eraser_ClearsHiddenBy_KeepsTheHideFlags_AndOtherAdmins()
    {
        await using var db = await FreshAsync();
        var gone = Guid.NewGuid();
        var other = Guid.NewGuid();
        var p1 = await AddProductAsync(db, "p1");
        var r1 = await AddRecipeAsync(db, "r1", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        var r2 = await AddRecipeAsync(db, "r2", lines: [(p1, Quantity.Of(1m, Unit.Gram), false)]);
        await new RecipeNutritionStore(db).UpsertAsync([Write(r1, 1m), Write(r2, 1m)], Token);
        await db.RecipeNutrition.Where(n => n.RecipeId == r1).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.HiddenByAdmin, true).SetProperty(n => n.HiddenAt, T0).SetProperty(n => n.HiddenBy, gone), Token);
        await db.RecipeNutrition.Where(n => n.RecipeId == r2).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.HiddenByAdmin, true).SetProperty(n => n.HiddenAt, T0).SetProperty(n => n.HiddenBy, other), Token);

        await using (var erase = database.CreateDbContext())
        {
            await new UserContentEraser(erase).EraseUserContentAsync(gone, Token);
        }

        var a = await ReadRowAsync(r1);
        a.HiddenBy.ShouldBeNull();
        a.HiddenByAdmin.ShouldBeTrue();
        a.HiddenAt.ShouldBe(T0);
        (await ReadRowAsync(r2)).HiddenBy.ShouldBe(other);
    }
}
