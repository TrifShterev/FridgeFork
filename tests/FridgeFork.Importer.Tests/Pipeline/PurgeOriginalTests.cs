using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Loading;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>`purge-original` removes only catalogue rows from the first (original-text) loader.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class PurgeOriginalTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Recipe Row(string slug, Origin origin, string? hash, string? externalId)
    {
        var recipe = new Recipe
        {
            Slug = slug,
            Origin = origin,
            Visibility = Visibility.Public,
            ExternalId = externalId,
            SourceHash = hash,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            Translations = [new RecipeTranslation { Lang = Language.Bg, Title = "ORIGINAL title " + slug, Status = TranslationStatus.Source, UpdatedAt = DateTime.UtcNow }],
        };
        recipe.Steps.Add(new RecipeStep
        {
            Order = 1,
            Translations = [new RecipeStepTranslation { Lang = Language.Bg, Text = "ORIGINAL step " + slug }],
        });
        return recipe;
    }

    private async Task SeedAsync()
    {
        await using (var db = database.CreateDbContext())
        {
            await new CatalogueLoader(db, TextWriter.Null).LoadAsync(
                CatalogueLoaderTests.Products(),
                [CatalogueLoaderTests.Loadable(1)],
                TestContext.Current.CancellationToken);
        }

        await using var legacy = database.CreateDbContext();
        legacy.Recipes.AddRange(
            Row("legacy-null-hash", Origin.Catalogue, null, "901"),
            Row("legacy-old-hash", Origin.Catalogue, "A3F9C2D1", "902"),
            Row("web-recipe", Origin.Web, null, null),
            Row("web-with-old-hash", Origin.Web, "A3F9C2D1", null));
        await legacy.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<string>> SlugsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.OrderBy(r => r.Slug).Select(r => r.Slug).ToListAsync(TestContext.Current.CancellationToken);
    }

    private static PipelineRunner Runner() => new(ImporterSettings.Load());

    [Fact]
    public async Task Confirmed_RemovesOnlyCatalogueRowsWithoutTheR1Stamp()
    {
        await SeedAsync();
        var before = await SlugsAsync();

        (await Runner().PurgeOriginalAsync(database.ConnectionString, confirm: true, TestContext.Current.CancellationToken)).ShouldBe(0);

        var after = await SlugsAsync();
        before.Count.ShouldBe(5);
        after.ShouldNotContain("legacy-null-hash");
        after.ShouldNotContain("legacy-old-hash");
        after.ShouldContain("web-recipe");
        after.ShouldContain("web-with-old-hash");
        after.Count.ShouldBe(3); // the r1 catalogue recipe plus the two non-catalogue recipes
        await using var db = database.CreateDbContext();
        (await db.Recipes.CountAsync(r => r.SourceHash!.StartsWith(CatalogueLoader.StampPrefix), TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task Confirmed_AlsoRemovesTheirTranslationsAndSteps_AndKeepsTheRest()
    {
        await SeedAsync();

        await Runner().PurgeOriginalAsync(database.ConnectionString, confirm: true, TestContext.Current.CancellationToken);

        await using var db = database.CreateDbContext();
        var titles = await db.RecipeTranslations.Select(t => t.Title).ToListAsync(TestContext.Current.CancellationToken);
        titles.ShouldNotContain(t => t.Contains("legacy-"));
        (await db.RecipeSteps.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2 + 1 + 1); // r1 recipe has 2, each web row 1
        (await db.Products.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2); // products stay
    }

    [Fact]
    public async Task WithoutConfirm_ItIsADryRun()
    {
        await SeedAsync();
        var before = await SlugsAsync();

        await Runner().PurgeOriginalAsync(database.ConnectionString, confirm: false, TestContext.Current.CancellationToken);

        (await SlugsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task WhenNothingIsLegacy_ItChangesNothing()
    {
        await using (var db = database.CreateDbContext())
        {
            await new CatalogueLoader(db, TextWriter.Null).LoadAsync(
                CatalogueLoaderTests.Products(),
                [CatalogueLoaderTests.Loadable(1), CatalogueLoaderTests.Loadable(2)],
                TestContext.Current.CancellationToken);
        }

        await Runner().PurgeOriginalAsync(database.ConnectionString, confirm: true, TestContext.Current.CancellationToken);

        (await SlugsAsync()).Count.ShouldBe(2);
    }
}
