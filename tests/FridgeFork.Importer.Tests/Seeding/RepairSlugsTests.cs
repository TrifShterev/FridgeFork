using System.Text.RegularExpressions;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Seeding;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Seeding;

/// <summary><c>repair-slugs</c>: unsafe slugs become [a-z0-9-], stay unique, avoid reserved words, are logged to CSV first, and a re-run is a no-op.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class RepairSlugsTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task SeedAsync(params string[] slugs)
    {
        var now = DateTime.UtcNow;
        await using var db = database.CreateDbContext();
        foreach (var slug in slugs)
        {
            var id = Guid.NewGuid();
            db.Recipes.Add(new Recipe
            {
                Id = id,
                Slug = slug,
                Minutes = 10,
                BaseServings = 2,
                Difficulty = Difficulty.Easy,
                Course = Course.Main,
                Cuisine = "italian",
                ClassificationStatus = ClassificationStatus.Confirmed,
                Origin = Origin.Catalogue,
                Visibility = Visibility.Public,
                ContentSource = ContentSource.Kaggle,
                CreatedAt = now,
                UpdatedAt = now,
                Translations = [new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = slug, Description = "d", Status = TranslationStatus.Source, UpdatedAt = now }],
            });
        }

        await db.SaveChangesAsync(Token);
    }

    private async Task<List<string>> SlugsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.Select(r => r.Slug).OrderBy(s => s).ToListAsync(Token);
    }

    private static async Task<int> RunAsync(string target, string csvDirectory, bool dryRun = false, StringWriter? log = null) =>
        await RepairSlugsCommand.RunAsync(target, dryRun, csvDirectory, log ?? new StringWriter(), Token);

    [Fact]
    public async Task UnsafeSlugs_BecomeSafe_Unique_AndAvoidTakenAndReservedWords()
    {
        await SeedAsync("manhattan-cepi:12509", "manhattan-cepi-12509", "Mixed:Case", "browse:", "ok-slug", "a:b", "a_b");
        using var dir = new TempDirectory();

        (await RunAsync(database.ConnectionString, dir.Path)).ShouldBe(0);

        var slugs = await SlugsAsync();
        slugs.Count.ShouldBe(7);
        slugs.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(7);
        slugs.ShouldAllBe(s => Regex.IsMatch(s, "^[a-z0-9]+(-[a-z0-9]+)*$"));
        slugs.ShouldContain("manhattan-cepi-12509");
        slugs.ShouldContain("manhattan-cepi-12509-2");
        slugs.ShouldContain("mixed-case");
        slugs.ShouldContain("ok-slug");
        slugs.ShouldNotContain("browse");
        slugs.ShouldContain("browse-2");
        slugs.Where(s => s.StartsWith("a-b", StringComparison.Ordinal)).Count().ShouldBe(2);
    }

    [Fact]
    public async Task WritesTheCsvBeforeUpdating_WithOldAndNewSlugs()
    {
        await SeedAsync("x:1");
        using var dir = new TempDirectory();

        await RunAsync(database.ConnectionString, dir.Path);

        var csv = Directory.GetFiles(dir.Path, "slug-repair-*.csv").ShouldHaveSingleItem();
        var text = await File.ReadAllTextAsync(csv, Token);
        text.ShouldStartWith("id,old,new");
        text.ShouldContain(",x:1,x-1");
    }

    [Fact]
    public async Task SecondRun_ChangesNothing_AndWritesNoCsv()
    {
        await SeedAsync("x:1", "y:2");
        using var dir = new TempDirectory();
        await RunAsync(database.ConnectionString, dir.Path);
        var after = await SlugsAsync();
        var files = Directory.GetFiles(dir.Path).Length;

        var log = new StringWriter();
        await RunAsync(database.ConnectionString, dir.Path, log: log);

        (await SlugsAsync()).ShouldBe(after);
        Directory.GetFiles(dir.Path).Length.ShouldBe(files);
        log.ToString().ShouldContain("unsafe slugs: 0");
    }

    [Fact]
    public async Task DryRun_ChangesNothing()
    {
        await SeedAsync("x:1");
        using var dir = new TempDirectory();

        await RunAsync(database.ConnectionString, dir.Path, dryRun: true);

        (await SlugsAsync()).ShouldBe(["x:1"]);
        Directory.GetFiles(dir.Path).ShouldBeEmpty();
    }
}

/// <summary>A catalogue load never produces a slug outside [a-z0-9-], even for an ExternalId containing ':'.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ColonExternalIdSlugTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ExternalIdWithColon_GivesASlugSafeSuffix_OnTitleCollision()
    {
        var first = Loadable("epi:12509");
        var second = Loadable("EPI:7");
        await using (var db = database.CreateDbContext())
        {
            await new FridgeFork.Importer.Loading.CatalogueLoader(db, TextWriter.Null)
                .LoadAsync(Loading.CatalogueLoaderTests.Products(), [first, second], TestContext.Current.CancellationToken);
        }

        await using var read = database.CreateDbContext();
        var slugs = await read.Recipes.Select(r => r.Slug).ToListAsync(TestContext.Current.CancellationToken);
        slugs.Count.ShouldBe(2);
        slugs.Distinct().Count().ShouldBe(2);
        slugs.ShouldAllBe(s => Regex.IsMatch(s, "^[a-z0-9]+(-[a-z0-9]+)*$"));
    }

    private static FridgeFork.Importer.Loading.LoadableRecipe Loadable(string externalId)
    {
        var loadable = Loading.CatalogueLoaderTests.Loadable(1);
        return loadable with { Mapped = loadable.Mapped with { ExternalId = externalId, SourceId = Math.Abs(externalId.GetHashCode()) % 1000 + 1 } };
    }
}
