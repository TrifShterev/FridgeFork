using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Loading;

/// <summary>
/// The load of English-source recipes (the Epicurious CSV): EN is the Source, BG and FI are Drafts, the slug comes from the
/// English title, and a second load over the same staging changes nothing. Against a real SQL Server (Testcontainers).
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CatalogueLoaderEnglishSourceTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static LoadableRecipe EnglishSourceRecipe(int id, string version = "v1")
    {
        var mapped = Make.Recipe(id, ["ориз", "лук"], notes: ["ORIGINAL-NOTE-" + id, null]);
        // Every language carries the same number of steps and notes: the loader indexes them by the source's counts.
        return new LoadableRecipe(
            mapped,
            new RecipeContent($"Български {id} {version}", null, [$"Bulgarian step {version} 1", $"Bulgarian step {version} 2"], [$"бележка {version}"]),
            new RecipeContent("Lemon Pasta Epicurious", "Bright and quick.", [$"Boil the pasta {version}.", "Toss with lemon."], [$"zest {version}"]),
            new RecipeContent($"Suomi {id} {version}", "Kuvaus", [$"Keitä {version}.", "Sekoita sitruunalla."], [$"sitruuna {version}"]),
            Course.Main,
            "italian",
            Difficulty.Easy);
    }

    private async Task<LoadResult> LoadAsync(params LoadableRecipe[] recipes)
    {
        await using var db = database.CreateDbContext();
        return await new CatalogueLoader(db, TextWriter.Null, Language.En)
            .LoadAsync(CatalogueLoaderTests.Products(), recipes, TestContext.Current.CancellationToken);
    }

    private async Task<Recipe> RecipeAsync(string externalId)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes
            .Include(r => r.Translations)
            .AsSplitQuery()
            .SingleAsync(r => r.ExternalId == externalId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task FirstLoad_EnglishIsTheSource_BulgarianAndFinnishAreDrafts_AndTheSlugComesFromTheEnglishTitle()
    {
        var result = await LoadAsync(EnglishSourceRecipe(1));

        result.RecipesInserted.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        recipe.Slug.ShouldBe("lemon-pasta-epicurious");
        recipe.Translations.Single(t => t.Lang == Language.En).Status.ShouldBe(TranslationStatus.Source);
        recipe.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("Lemon Pasta Epicurious");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Status.ShouldBe(TranslationStatus.Draft);
        recipe.Translations.Single(t => t.Lang == Language.Fi).Status.ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task SecondLoad_OverTheSameStaging_ChangesNothing()
    {
        await LoadAsync(EnglishSourceRecipe(1));

        var second = await LoadAsync(EnglishSourceRecipe(1));

        second.RecipesInserted.ShouldBe(0);
        second.RecipesUpdated.ShouldBe(0);
        second.RecipesUnchanged.ShouldBe(1);
    }
}
