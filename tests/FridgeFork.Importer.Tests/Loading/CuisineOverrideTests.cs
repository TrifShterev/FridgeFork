using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Loading;

/// <summary>The <c>import-ids --cuisine</c> override, against a real SQL Server 2025 (Testcontainers; no AI).</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CuisineOverrideTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task LoadAsync(params LoadableRecipe[] recipes)
    {
        await using var db = database.CreateDbContext();
        await new CatalogueLoader(db, TextWriter.Null).LoadAsync(CatalogueLoaderTests.Products(ProductCategory.Vegetables), recipes, TestContext.Current.CancellationToken);
    }

    private async Task<int> OverrideAsync(string cuisine, params string[] externalIds)
    {
        await using var db = database.CreateDbContext();
        return await CuisineOverride.ApplyAsync(db, externalIds, cuisine, TestContext.Current.CancellationToken);
    }

    private async Task<Recipe> RecipeAsync(string externalId)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes
            .Include(r => r.Translations)
            .Include(r => r.Steps).ThenInclude(s => s.Translations)
            .AsSplitQuery()
            .SingleAsync(r => r.ExternalId == externalId, TestContext.Current.CancellationToken);
    }

    private async Task UpdateAsync(string externalId, Action<Recipe> change)
    {
        await using var db = database.CreateDbContext();
        var recipe = await db.Recipes.SingleAsync(r => r.ExternalId == externalId, TestContext.Current.CancellationToken);
        change(recipe);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ChangesASuggestedRecipe_AndReturnsHowManyChanged()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"), CatalogueLoaderTests.Loadable(2, cuisine: "greek"));

        var changed = await OverrideAsync("nordic", "1", "2");

        changed.ShouldBe(2);
        (await RecipeAsync("1")).Cuisine.ShouldBe("nordic");
        (await RecipeAsync("2")).Cuisine.ShouldBe("nordic");
    }

    [Fact]
    public async Task ChangesAConfirmedRecipe_WithoutAlteringItsClassificationStatus()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"));
        await UpdateAsync("1", r => r.ClassificationStatus = ClassificationStatus.Confirmed);

        var changed = await OverrideAsync("nordic", "1");

        changed.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        recipe.Cuisine.ShouldBe("nordic");
        recipe.ClassificationStatus.ShouldBe(ClassificationStatus.Confirmed);
    }

    [Fact]
    public async Task LeavesCourseAndDifficultyAlone()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, course: Course.Dessert, cuisine: "italian"));

        await OverrideAsync("nordic", "1");

        var recipe = await RecipeAsync("1");
        recipe.Course.ShouldBe(Course.Dessert);
        recipe.Difficulty.ShouldBe(Difficulty.Easy);
    }

    [Fact]
    public async Task OnlyTouchesTheNamedIds()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"), CatalogueLoaderTests.Loadable(2, cuisine: "greek"));

        var changed = await OverrideAsync("nordic", "1");

        changed.ShouldBe(1);
        (await RecipeAsync("2")).Cuisine.ShouldBe("greek");
    }

    [Fact]
    public async Task SkipsSoftDeletedRecipes()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"), CatalogueLoaderTests.Loadable(2, cuisine: "italian"));
        await UpdateAsync("1", r => r.DeletedAt = DateTime.UtcNow);

        var changed = await OverrideAsync("nordic", "1", "2");

        changed.ShouldBe(1);
        (await RecipeAsync("1")).Cuisine.ShouldBe("italian");
        (await RecipeAsync("2")).Cuisine.ShouldBe("nordic");
    }

    [Fact]
    public async Task SkipsRecipesThatAreNotCatalogue()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"), CatalogueLoaderTests.Loadable(2, cuisine: "italian"));
        await UpdateAsync("1", r => r.Origin = Origin.User);

        var changed = await OverrideAsync("nordic", "1", "2");

        changed.ShouldBe(1);
        (await RecipeAsync("1")).Cuisine.ShouldBe("italian");
        (await RecipeAsync("2")).Cuisine.ShouldBe("nordic");
    }

    [Fact]
    public async Task AnUnknownId_ChangesNothing()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"));

        (await OverrideAsync("nordic", "404")).ShouldBe(0);
        (await RecipeAsync("1")).Cuisine.ShouldBe("italian");
    }

    [Fact]
    public async Task ASecondRun_ReturnsZero_AndDoesNotTouchUpdatedAt()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, cuisine: "italian"));
        (await OverrideAsync("nordic", "1")).ShouldBe(1);
        var after = (await RecipeAsync("1")).UpdatedAt;

        var second = await OverrideAsync("nordic", "1");

        second.ShouldBe(0);
        (await RecipeAsync("1")).UpdatedAt.ShouldBe(after);
    }

    [Fact]
    public async Task AReviewedRecipe_GetsTheCuisine_AndTheEnFiTextIsUnchanged()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, "v1", cuisine: "italian"));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations
                .Where(t => t.Lang != Language.Bg)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed), TestContext.Current.CancellationToken);
        }

        var before = await RecipeAsync("1");
        await OverrideAsync("nordic", "1");
        var after = await RecipeAsync("1");

        after.Cuisine.ShouldBe("nordic");
        AssertSameText(before, after);
    }

    // ------------------------------------------------------------ the load that follows a cuisine override

    [Fact]
    public async Task LoadingAReviewedRecipeWithAnOverriddenCuisine_ChangesTheCuisine_AndKeepsReviewedEnFiText()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, "v1", cuisine: "italian"));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations
                .Where(t => t.Lang == Language.En)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed).SetProperty(t => t.Title, "Human reviewed title"), TestContext.Current.CancellationToken);
        }

        var before = await RecipeAsync("1");

        // What import-ids does: the staged cuisine is forced, the AI text of this run is a new draft ("v2").
        await LoadAsync(CatalogueLoaderTests.Loadable(1, "v2", cuisine: "nordic"));
        var after = await RecipeAsync("1");

        after.Cuisine.ShouldBe("nordic");
        after.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("Human reviewed title");
        AssertSameText(before, after);
    }

    [Fact]
    public async Task LoadingAConfirmedReviewedRecipe_ThenOverriding_ChangesTheCuisineOnly()
    {
        await LoadAsync(CatalogueLoaderTests.Loadable(1, "v1", cuisine: "italian"));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations
                .Where(t => t.Lang != Language.Bg)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed), TestContext.Current.CancellationToken);
            await db.Recipes.ExecuteUpdateAsync(s => s.SetProperty(r => r.ClassificationStatus, ClassificationStatus.Confirmed), TestContext.Current.CancellationToken);
        }

        var before = await RecipeAsync("1");
        await LoadAsync(CatalogueLoaderTests.Loadable(1, "v2", cuisine: "nordic"));
        (await RecipeAsync("1")).Cuisine.ShouldBe("italian"); // the loader keeps a Confirmed classification
        (await OverrideAsync("nordic", "1")).ShouldBe(1); // the explicit operator override wins

        var after = await RecipeAsync("1");
        after.Cuisine.ShouldBe("nordic");
        after.ClassificationStatus.ShouldBe(ClassificationStatus.Confirmed);
        AssertSameText(before, after);
    }

    private static void AssertSameText(Recipe before, Recipe after)
    {
        foreach (var lang in new[] { Language.Bg, Language.En, Language.Fi })
        {
            var b = before.Translations.Single(t => t.Lang == lang);
            var a = after.Translations.Single(t => t.Lang == lang);
            a.Title.ShouldBe(b.Title);
            a.Description.ShouldBe(b.Description);
            a.Status.ShouldBe(b.Status);
            var beforeSteps = before.Steps.OrderBy(s => s.Order).Select(s => s.Translations.Single(t => t.Lang == lang).Text).ToList();
            var afterSteps = after.Steps.OrderBy(s => s.Order).Select(s => s.Translations.Single(t => t.Lang == lang).Text).ToList();
            afterSteps.ShouldBe(beforeSteps);
        }
    }
}
