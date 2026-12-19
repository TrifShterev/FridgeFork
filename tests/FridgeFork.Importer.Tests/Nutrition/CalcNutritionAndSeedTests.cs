using System.Globalization;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Seeding;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>
/// <c>calc-nutrition</c> (scopes, dry run, report) and the nutrition part of <c>seed --profile e2e</c> against a real SQL Server
/// (nutrition plan sections 7.3, M6): the seed is idempotent and gives the documented High/Medium/Low/Unavailable mix.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CalcNutritionAndSeedTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task SeedAsync(bool reset = false) =>
        E2eSeeder.RunAsync(new SeedOptions(database.ConnectionString, Reset: reset), TextWriter.Null, Token);

    private async Task<(int Code, string Output)> CalcAsync(CalcScope scope, string? slug = null, bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        var log = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CalcNutritionCommand.RunAsync(db, scope, slug, dryRun, _temp.Path, log, Token);
        return (code, log.ToString());
    }

    private async Task<Dictionary<Guid, RecipeNutrition>> RowsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.RecipeNutrition.AsNoTracking().ToDictionaryAsync(n => n.RecipeId, Token);
    }

    // ---------------------------------------------------------------- e2e seed

    [Fact]
    public async Task Seed_GivesTheDocumentedStatusMix_WithButterSuggested()
    {
        await SeedAsync();

        var rows = (await RowsAsync()).Values;
        var mix = rows.GroupBy(n => n.Status).ToDictionary(g => g.Key, g => g.Count());
        mix[NutritionStatus.High].ShouldBe(1);
        mix[NutritionStatus.Medium].ShouldBe(2);
        mix[NutritionStatus.Low].ShouldBe(5);
        mix[NutritionStatus.Unavailable].ShouldBe(32);
        mix.Count.ShouldBe(4);

        await using var db = database.CreateDbContext();
        var butter = await db.ProductNutritionProfiles.AsNoTracking()
            .SingleAsync(p => db.Products.Any(x => x.Id == p.ProductId && x.ExternalId == "e2e:butter"), Token);
        butter.MatchStatus.ShouldBe(NutritionMatchStatus.Suggested);
        (await db.ProductNutritionProfiles.AsNoTracking()
            .CountAsync(p => p.MatchStatus == NutritionMatchStatus.Suggested, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task Seed_IsIdempotent_AReRunChangesNoNutritionRow_AndAResetRestoresTheSameMix()
    {
        await SeedAsync();
        var first = await RowsAsync();

        await SeedAsync();
        var second = await RowsAsync();

        second.Keys.ShouldBe(first.Keys, ignoreOrder: true);
        foreach (var (id, row) in first)
        {
            var again = second[id];
            (again.Status, again.EnergyKcal, again.CalcVersion, again.CalculatedAt, again.IsStale)
                .ShouldBe((row.Status, row.EnergyKcal, row.CalcVersion, row.CalculatedAt, row.IsStale));
            again.InputHash.SequenceEqual(row.InputHash).ShouldBeTrue();
        }

        await using var db = database.CreateDbContext();
        (await db.RecipeNutritionHistory.CountAsync(Token)).ShouldBe(first.Count);

        await SeedAsync(reset: true);
        (await RowsAsync()).Values.Count(n => n.Status == NutritionStatus.High).ShouldBe(1);
        (await RowsAsync()).Values.Count(n => n.Status == NutritionStatus.Medium).ShouldBe(2);
    }

    // ---------------------------------------------------------------- scopes

    [Fact]
    public async Task All_RecalculatesEveryRecipeThatIsNotDeleted()
    {
        await SeedAsync();
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.ExecuteDeleteAsync(Token);
            var one = await db.Recipes.OrderBy(r => r.Id).FirstAsync(Token);
            one.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        }

        var (code, output) = await CalcAsync(CalcScope.All);

        code.ShouldBe(0);
        await using var read = database.CreateDbContext();
        var live = await read.Recipes.CountAsync(r => r.DeletedAt == null, Token);
        (await RowsAsync()).Count.ShouldBe(live);
        output.ShouldContain($"{live:N0} recipes");
    }

    [Fact]
    public async Task Stale_PicksStaleRows_OldVersions_AndRecipesWithoutARow_Only()
    {
        await SeedAsync();
        var before = await RowsAsync();
        var ids = before.Keys.OrderBy(i => i).ToList();
        var (stale, old, missing, untouched) = (ids[0], ids[1], ids[2], ids[3]);
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.Where(n => n.RecipeId == stale).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true).SetProperty(n => n.StaleSince, DateTime.UtcNow), Token);
            await db.RecipeNutrition.Where(n => n.RecipeId == old).ExecuteUpdateAsync(s => s.SetProperty(n => n.CalcVersion, 0), Token);
            await db.RecipeNutrition.Where(n => n.RecipeId == missing).ExecuteDeleteAsync(Token);
        }

        var (_, output) = await CalcAsync(CalcScope.Stale);

        output.ShouldContain("3 recipes");
        var after = await RowsAsync();
        after[stale].IsStale.ShouldBeFalse();
        after[old].CalcVersion.ShouldBeGreaterThan(0);
        after.ShouldContainKey(missing);
        after[untouched].CalculatedAt.ShouldBe(before[untouched].CalculatedAt);
    }

    [Fact]
    public async Task Recipe_RecalculatesOnlyThatSlug_AndAnUnknownSlugExitsWithTwo()
    {
        await SeedAsync();
        var slug = "sweet-pancakes";
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.ExecuteUpdateAsync(s => s.SetProperty(n => n.CalcVersion, 0), Token);
        }

        var (code, output) = await CalcAsync(CalcScope.Recipe, slug);

        code.ShouldBe(0);
        output.ShouldContain("1 recipes");
        await using var read = database.CreateDbContext();
        var target = await read.Recipes.AsNoTracking().SingleAsync(r => r.Slug == slug, Token);
        var rows = await RowsAsync();
        rows[target.Id].CalcVersion.ShouldBeGreaterThan(0);
        rows.Where(p => p.Key != target.Id).ShouldAllBe(p => p.Value.CalcVersion == 0);

        (await CalcAsync(CalcScope.Recipe, "no-such-recipe")).Code.ShouldBe(2);
    }

    [Fact]
    public async Task DryRun_WritesNoRows_ButStillWritesTheReport()
    {
        await SeedAsync();
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.ExecuteDeleteAsync(Token);
            await db.RecipeNutritionHistory.ExecuteDeleteAsync(Token);
        }

        var (code, output) = await CalcAsync(CalcScope.All, dryRun: true);

        code.ShouldBe(0);
        output.ShouldContain("dry run");
        (await RowsAsync()).ShouldBeEmpty();
        await using var read = database.CreateDbContext();
        (await read.RecipeNutritionHistory.CountAsync(Token)).ShouldBe(0);
        File.Exists(CalcNutritionCommand.ReportPath(_temp.Path)).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- report

    [Fact]
    public async Task Report_ShowsBlockerRecipeCounts_SoleCounts_AndTheUnitOfNoDensityAndNoUnitWeight()
    {
        await using (var db = database.CreateDbContext())
        {
            var sources = await SourcesAsync(db, Token);
            var food = Food(sources["fineli"], "100", en: "Flour", kcal: 340m); // no portions: no density, no piece weight
            db.FoodNutrition.Add(food);
            var a = Product("p:a", en: "Alpha");
            var b = Product("p:b", en: "Beta");
            db.Products.AddRange(a, b);
            await db.SaveChangesAsync(Token);
            db.ProductNutritionProfiles.Add(Profile(a.Id, food.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, Now));
            db.ProductNutritionProfiles.Add(Profile(b.Id, null, NutritionMatchStatus.Unmatched, null));
            await db.SaveChangesAsync(Token);

            Recipe Make(string slug, params (Product P, Quantity Q)[] lines)
            {
                var r = new Recipe { Slug = slug, BaseServings = 2, CreatedAt = Now, UpdatedAt = Now };
                var pos = 1;
                foreach (var (p, q) in lines)
                {
                    r.Ingredients.Add(new RecipeIngredient { ProductId = p.Id, Position = pos++, Quantity = q });
                }

                return r;
            }

            db.Recipes.AddRange(
                Make("r1", (a, Quantity.Of(1, Unit.Millilitre))),                                        // Alpha alone: sole
                Make("r2", (a, Quantity.Of(1, Unit.Millilitre)), (b, Quantity.Of(1, Unit.Gram))),        // two blockers: not sole
                Make("r3", (a, Quantity.Of(1, Unit.Piece))));                                            // Alpha alone again: sole
            await db.SaveChangesAsync(Token);
        }

        var (_, output) = await CalcAsync(CalcScope.All);

        var csv = (await File.ReadAllLinesAsync(CalcNutritionCommand.ReportPath(_temp.Path), Token)).ToList();
        csv[0].ShouldBe("section,key,name,detail,n1,n2,n3");
        csv.ShouldContain(l => l.StartsWith("status,", StringComparison.Ordinal));
        csv.ShouldContain(l => l.StartsWith("exclusion_reason,", StringComparison.Ordinal));
        var alpha = csv.Single(l => l.StartsWith("top_blocker,", StringComparison.Ordinal) && l.Contains(",Alpha,", StringComparison.Ordinal));
        alpha.ShouldContain("NoDensity(Millilitre) x2");
        alpha.ShouldContain("NoUnitWeight(Piece) x1");
        var cells = alpha.Split(',');
        cells[^3].ShouldBe("3"); // recipes it blocks
        cells[^2].ShouldBe("2"); // recipes in which it is the only blocker
        var beta = csv.Single(l => l.StartsWith("top_blocker,", StringComparison.Ordinal) && l.Contains(",Beta,", StringComparison.Ordinal));
        var betaCells = beta.Split(',');
        betaCells[^3].ShouldBe("1");
        betaCells[^2].ShouldBe("0");
        output.ShouldContain("Top blockers");
        output.ShouldContain("NoDensity(Millilitre)");
    }
}
