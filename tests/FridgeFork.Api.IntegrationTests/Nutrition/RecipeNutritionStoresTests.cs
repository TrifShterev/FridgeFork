using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// <see cref="RecipeNutritionAdminStore"/> (lookup, hide outcomes, audit in the same commit, source codes) and the nutrition
/// projection of <see cref="CatalogueReader"/>, over the shopping-list seed (recipes soup, pasta, cake, stew).
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RecipeNutritionStoresTests(SqlServerFixture database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private async Task<FridgeForkDbContext> SeededAsync()
    {
        await database.ResetAsync(Token);
        var db = database.CreateDbContext();
        await ShoppingSeed.SeedAsync(db);
        return db;
    }

    /// <summary>A context without the retrying execution strategy (no buffered results): the readers must work on it too.</summary>
    private FridgeForkDbContext NonRetryingContext()
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(database.ConnectionString, enableRetryOnFailure: false);
        return new FridgeForkDbContext(options.Options);
    }

    private static RecipeNutritionWrite Write(Guid recipeId, NutritionStatus status = NutritionStatus.High, bool needsReview = false) =>
        new(recipeId, 1, Enumerable.Repeat((byte)1, 32).ToArray(), status,
            status == NutritionStatus.Unavailable ? null : new NutrientValues(800m, 20m, 100m, 10m, 4m, 6m, 1m),
            4, null, 3, 3, needsReview, NutritionTrigger.Import, T0);

    private static RecipeNutritionHiddenChange Hide(Guid recipe, bool hidden, Guid actor, DateTime at) =>
        new(recipe, hidden, actor, at, new AuditEntry(actor, AuditActions.NutritionRecipeHidden, "Recipe", recipe.ToString(), null, "{}"));

    private async Task<Guid> FoodAsync(FridgeForkDbContext db, string source)
    {
        var src = await db.NutritionSources.FirstOrDefaultAsync(s => s.Code == source, Token);
        if (src is null)
        {
            src = new NutritionSource { Code = source, Name = source, AttributionText = source, ImportedAt = T0 };
            db.NutritionSources.Add(src);
        }

        var food = new FoodNutrition
        {
            Source = src,
            SourceFoodId = Guid.NewGuid().ToString("N")[..12],
            State = FoodState.Raw,
            EnergyKcal = 100m,
            ImportedAt = T0,
            UpdatedAt = T0,
        };
        db.FoodNutrition.Add(food);
        await db.SaveChangesAsync(Token);
        return food.Id;
    }

    private static async Task MapAsync(FridgeForkDbContext db, Guid product, Guid? food, NutritionMatchStatus status)
    {
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile { ProductId = product, FoodNutritionId = food, MatchStatus = status, UpdatedAt = T0 });
        await db.SaveChangesAsync(Token);
    }

    // ---------------------------------------------------------------- RecipeNutritionAdminStore

    [Fact]
    public async Task Admin_Get_UnknownRecipe_IsNull_AndANotCalculatedOneHasNoRow()
    {
        await using var db = await SeededAsync();
        await using var api = NonRetryingContext();
        var store = new RecipeNutritionAdminStore(api);

        (await store.GetAsync(Guid.NewGuid(), Token)).ShouldBeNull();
        var lookup = (await store.GetAsync(ShoppingSeed.Soup, Token)).ShouldNotBeNull();
        lookup.Slug.ShouldBe("tomato-soup");
        lookup.Nutrition.ShouldBeNull();
    }

    [Fact]
    public async Task Admin_SetHidden_Outcomes_AndTheFirstHiddenAtIsKeptOnAReHide()
    {
        await using var db = await SeededAsync();
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup)], Token);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await using var s1 = database.CreateDbContext();
        (await new RecipeNutritionAdminStore(s1).SetHiddenAsync(Hide(Guid.NewGuid(), true, first, T0), Token)).ShouldBe(RecipeNutritionHiddenOutcome.RecipeNotFound);
        (await new RecipeNutritionAdminStore(s1).SetHiddenAsync(Hide(ShoppingSeed.Pasta, true, first, T0), Token)).ShouldBe(RecipeNutritionHiddenOutcome.NotCalculated);
        (await new RecipeNutritionAdminStore(s1).SetHiddenAsync(Hide(ShoppingSeed.Soup, true, first, T0), Token)).ShouldBe(RecipeNutritionHiddenOutcome.Changed);

        await using var s2 = database.CreateDbContext();
        (await new RecipeNutritionAdminStore(s2).SetHiddenAsync(Hide(ShoppingSeed.Soup, true, second, T0.AddHours(5)), Token)).ShouldBe(RecipeNutritionHiddenOutcome.Unchanged);

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == ShoppingSeed.Soup, Token);
        row.HiddenByAdmin.ShouldBeTrue();
        row.HiddenAt.ShouldBe(T0);
        row.HiddenBy.ShouldBe(first);
        row.Status.ShouldBe(NutritionStatus.High);
        row.EnergyKcal.ShouldBe(800m);
        (await read.RecipeNutritionHistory.CountAsync(Token)).ShouldBe(1); // no history row from a hide

        // Audited in the same commit, also when nothing changed; never when the recipe or the row is missing.
        (await read.AuditLogs.CountAsync(a => a.Action == AuditActions.NutritionRecipeHidden, Token)).ShouldBe(2);
    }

    [Fact]
    public async Task Admin_SetHidden_False_ClearsTheColumns_AndAnUnhiddenRowIsUnchanged()
    {
        await using var db = await SeededAsync();
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup)], Token);
        var actor = Guid.NewGuid();
        await using var s = database.CreateDbContext();
        var store = new RecipeNutritionAdminStore(s);

        (await store.SetHiddenAsync(Hide(ShoppingSeed.Soup, false, actor, T0), Token)).ShouldBe(RecipeNutritionHiddenOutcome.Unchanged);
        (await store.SetHiddenAsync(Hide(ShoppingSeed.Soup, true, actor, T0), Token)).ShouldBe(RecipeNutritionHiddenOutcome.Changed);
        (await store.SetHiddenAsync(Hide(ShoppingSeed.Soup, false, actor, T0.AddHours(1)), Token)).ShouldBe(RecipeNutritionHiddenOutcome.Changed);

        await using var read = database.CreateDbContext();
        var row = await read.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == ShoppingSeed.Soup, Token);
        row.HiddenByAdmin.ShouldBeFalse();
        row.HiddenAt.ShouldBeNull();
        row.HiddenBy.ShouldBeNull();
        (await read.AuditLogs.CountAsync(a => a.Action == AuditActions.NutritionRecipeHidden, Token)).ShouldBe(3);
    }

    [Fact]
    public async Task Admin_SetHidden_UnknownRecipeOrNoRow_WritesNoAudit()
    {
        await using var db = await SeededAsync();
        var store = new RecipeNutritionAdminStore(db);

        await store.SetHiddenAsync(Hide(Guid.NewGuid(), true, Guid.NewGuid(), T0), Token);
        await store.SetHiddenAsync(Hide(ShoppingSeed.Stew, true, Guid.NewGuid(), T0), Token);

        await using var read = database.CreateDbContext();
        (await read.AuditLogs.CountAsync(Token)).ShouldBe(0);
    }

    [Fact]
    public async Task Admin_SourceCodes_CountSuggestedAndConfirmed_IgnoreTheRest_AreDistinct_AndOrdinal()
    {
        await using var db = await SeededAsync();
        var usda = await FoodAsync(db, "usda-sr");
        var fineli = await FoodAsync(db, "fineli");
        var fineli2 = await FoodAsync(db, "fineli");
        var ncpha = await FoodAsync(db, "ncpha");
        var admin = await FoodAsync(db, "admin");
        // Soup: tomato (confirmed, usda), salt (suggested, fineli), basil (optional line, ncpha: ignored).
        await MapAsync(db, ShoppingSeed.Tomato, usda, NutritionMatchStatus.Confirmed);
        await MapAsync(db, ShoppingSeed.Salt, fineli, NutritionMatchStatus.Suggested);
        await MapAsync(db, ShoppingSeed.Basil, ncpha, NutritionMatchStatus.Confirmed);
        // Pasta also has flour and milk: NoMatch (with a stale food) and Unmatched never count; a second fineli food is distinct-collapsed.
        await MapAsync(db, ShoppingSeed.Flour, admin, NutritionMatchStatus.NoMatch);
        await MapAsync(db, ShoppingSeed.Milk, fineli2, NutritionMatchStatus.Unmatched);
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup), Write(ShoppingSeed.Pasta)], Token);

        await using var read = NonRetryingContext();
        var store = new RecipeNutritionAdminStore(read);

        (await store.GetAsync(ShoppingSeed.Soup, Token))!.Nutrition!.SourceCodes.ShouldBe(["fineli", "usda-sr"]);
        (await store.GetAsync(ShoppingSeed.Pasta, Token))!.Nutrition!.SourceCodes.ShouldBe(["fineli", "usda-sr"]);
    }

    [Fact]
    public async Task Admin_Get_CarriesTheStoredRow_FinalWeight_AndTheFlags()
    {
        await using var db = await SeededAsync();
        await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup).ExecuteUpdateAsync(s => s.SetProperty(r => r.FinalWeightGrams, 700), Token);
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup, NutritionStatus.Medium, needsReview: true)], Token);
        var actor = Guid.NewGuid();
        await new RecipeNutritionAdminStore(db).SetHiddenAsync(Hide(ShoppingSeed.Soup, true, actor, T0), Token);

        await using var read = NonRetryingContext();
        var n = (await new RecipeNutritionAdminStore(read).GetAsync(ShoppingSeed.Soup, Token))!.Nutrition!;

        n.Status.ShouldBe(NutritionStatus.Medium);
        n.NeedsReview.ShouldBeTrue();
        n.HiddenByAdmin.ShouldBeTrue();
        n.HiddenBy.ShouldBe(actor);
        n.FinalWeightGrams.ShouldBe(700);
        n.Total!.EnergyKcal.ShouldBe(800m);
        n.BaseServings.ShouldBe(4);
    }

    [Fact]
    public async Task DetailReader_GetBySlug_CarriesTheNutritionRow_OnANonRetryingContext()
    {
        await using var db = await SeededAsync();
        await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup).ExecuteUpdateAsync(s => s.SetProperty(r => r.FinalWeightGrams, 700), Token);
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup, NutritionStatus.Medium, needsReview: true)], Token);

        await using var read = NonRetryingContext();
        var detail = (await new RecipeDetailReader(read).GetBySlugAsync("tomato-soup", Language.Bg, Token)).ShouldNotBeNull();

        var n = detail.Nutrition.ShouldNotBeNull();
        n.Status.ShouldBe(NutritionStatus.Medium);
        n.NeedsReview.ShouldBeTrue();
        n.FinalWeightGrams.ShouldBe(700);
        n.Total!.EnergyKcal.ShouldBe(800m);
        n.BaseServings.ShouldBe(4);
    }

    // ---------------------------------------------------------------- CatalogueReader

    [Fact]
    public async Task Reader_Nutrition_IsNullWithoutARow_AndForAnUnavailableRowThatIsNotHidden()
    {
        await using var db = await SeededAsync();
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Pasta, NutritionStatus.Unavailable)], Token);

        await using var read = database.CreateDbContext();
        var rows = (await new CatalogueReader(read).ReadAllAsync(Token)).Recipes.ToDictionary(r => r.Id);

        rows[ShoppingSeed.Soup].Nutrition.ShouldBeNull();
        rows[ShoppingSeed.Pasta].Nutrition.ShouldBeNull();
    }

    [Theory]
    [InlineData(NutritionStatus.High)]
    [InlineData(NutritionStatus.Medium)]
    [InlineData(NutritionStatus.Low)]
    public async Task Reader_Nutrition_IsSetForHighMediumAndLow(NutritionStatus status)
    {
        await using var db = await SeededAsync();
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup, status, needsReview: true)], Token);

        await using var read = database.CreateDbContext();
        var all = (await new CatalogueReader(read).ReadAllAsync(Token)).Recipes.Single(r => r.Id == ShoppingSeed.Soup).Nutrition;
        var some = (await new CatalogueReader(read).ReadRecipesAsync([ShoppingSeed.Soup], Token)).Recipes.Single().Nutrition;

        foreach (var n in new[] { all, some })
        {
            n.ShouldNotBeNull();
            n.Status.ShouldBe(status);
            n.EnergyKcal.ShouldBe(800m);
            n.BaseServings.ShouldBe(4);
            n.NeedsReview.ShouldBeTrue();
            n.HiddenByAdmin.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Reader_Nutrition_IsSetForAHiddenUnavailableRow()
    {
        await using var db = await SeededAsync();
        await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup, NutritionStatus.Unavailable)], Token);
        await new RecipeNutritionAdminStore(db).SetHiddenAsync(Hide(ShoppingSeed.Soup, true, Guid.NewGuid(), T0), Token);

        await using var read = database.CreateDbContext();
        var n = (await new CatalogueReader(read).ReadAllAsync(Token)).Recipes.Single(r => r.Id == ShoppingSeed.Soup).Nutrition;

        n.ShouldNotBeNull();
        n.Status.ShouldBe(NutritionStatus.Unavailable);
        n.HiddenByAdmin.ShouldBeTrue();
        n.EnergyKcal.ShouldBeNull();
    }
}
