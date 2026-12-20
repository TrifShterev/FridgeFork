using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Loading;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>
/// The nutrition import against a real SQL Server: the catalogue loader's servings guard (nutrition plan section 5.6), the
/// idempotent reference-food upsert, and the carbohydrate-method verdict of the НЦОЗА table.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class NutritionImportDatabaseTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- servings guard in the loader

    private async Task LoadGotvachAsync(LoadableRecipe recipe)
    {
        await using var db = database.CreateDbContext();
        await new CatalogueLoader(db, TextWriter.Null).LoadAsync(CatalogueLoaderTests.Products(), [recipe], Token);
    }

    private async Task<(ServingsSource Source, int Servings)> StoredAsync(string externalId)
    {
        await using var db = database.CreateDbContext();
        var row = await db.Recipes.AsNoTracking().Where(r => r.ExternalId == externalId)
            .Select(r => new { r.ServingsSource, r.BaseServings }).SingleAsync(Token);
        return (row.ServingsSource, row.BaseServings);
    }

    [Fact]
    public async Task Loader_NewRecipes_GetServingsSourceFromTheirContentSource()
    {
        await LoadGotvachAsync(CatalogueLoaderTests.Loadable(1));
        var kaggle = Make.Recipe(2, ["ориз", "лук"], notes: ["ORIGINAL-NOTE-2", null]) with { ContentSource = ContentSource.Kaggle };
        await using (var db = database.CreateDbContext())
        {
            var english = new LoadableRecipe(
                kaggle,
                new RecipeContent("Български 2", null, ["Стъпка 1", "Стъпка 2"], ["бележка"]),
                new RecipeContent("Epicurious soup", "Desc", ["Boil.", "Serve."], ["note"]),
                new RecipeContent("Suomi 2", "Kuvaus", ["Keitä.", "Tarjoile."], ["muistiinpano"]),
                Course.Main,
                "american",
                Difficulty.Easy);
            await new CatalogueLoader(db, TextWriter.Null, Language.En).LoadAsync(CatalogueLoaderTests.Products(), [english], Token);
        }

        (await StoredAsync("1")).Source.ShouldBe(ServingsSource.Source);
        (await StoredAsync("2")).Source.ShouldBe(ServingsSource.AiEstimated);
    }

    [Theory]
    [InlineData(ServingsSource.Source, 6)]
    [InlineData(ServingsSource.AiEstimated, 6)]
    [InlineData(ServingsSource.SourceText, 4)]
    [InlineData(ServingsSource.AiVerified, 4)]
    [InlineData(ServingsSource.AiCorrected, 4)]
    [InlineData(ServingsSource.Admin, 4)]
    public async Task Loader_AReimport_KeepsProtectedServings_AndUpdatesTheOthers(ServingsSource stored, int expectedServings)
    {
        await LoadGotvachAsync(CatalogueLoaderTests.Loadable(1));
        await using (var db = database.CreateDbContext())
        {
            (await db.Recipes.Where(r => r.ExternalId == "1").ExecuteUpdateAsync(s => s.SetProperty(r => r.ServingsSource, stored), Token)).ShouldBe(1);
        }

        var changed = Make.Recipe(1, ["ориз", "лук"], notes: ["ORIGINAL-NOTE-1", null]) with { BaseServings = 6, SourceHash = "hash-1-changed" };
        await LoadGotvachAsync(CatalogueLoaderTests.Loadable(1, "v2", mapped: changed));

        (await StoredAsync("1")).ShouldBe((stored, expectedServings));
    }

    // ---------------------------------------------------------------- the reference-food upsert

    private static ParsedFood Food(string id, decimal energy, string name = "Flour", params ParsedPortion[] portions) => new()
    {
        SourceFoodId = id,
        State = FoodState.Raw,
        EnergyKcal = energy,
        ProteinG = 10m,
        CarbohydrateG = 70m,
        FatG = 1m,
        FibreG = 3m,
        Names = [(Language.En, name), (Language.Fi, name + " FI")],
        Portions = [.. portions],
    };

    private async Task<UpsertCounts> UpsertAsync(IReadOnlyList<ParsedFood> foods, DateTime now, bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        return await NutritionSourceUpserter.UpsertAsync(db, FineliParser.Source, foods, now, dryRun, Token);
    }

    [Fact]
    public async Task Upsert_IsIdempotent_ASecondRunChangesNothing()
    {
        ParsedFood[] foods =
        [
            Food("1", 345m, "Flour", new ParsedPortion("DL", Unit.Millilitre, 100m, 55m, 100m)),
            Food("2", 100m, "Egg", new ParsedPortion("KPL_M", Unit.Piece, 1m, 55m, null)),
        ];

        var first = await UpsertAsync(foods, Now);
        var second = await UpsertAsync(foods, Now.AddDays(1));

        first.ShouldBe(new UpsertCounts(2, 0, 0, 0, 4, 2));
        second.Inserted.ShouldBe(0);
        second.Updated.ShouldBe(0);
        second.Unchanged.ShouldBe(2);
        second.Retired.ShouldBe(0);
        await using var db = database.CreateDbContext();
        (await db.NutritionSources.CountAsync(Token)).ShouldBe(1);
        (await db.FoodNutrition.CountAsync(Token)).ShouldBe(2);
        (await db.FoodNutritionNames.CountAsync(Token)).ShouldBe(4);
        (await db.FoodPortions.CountAsync(Token)).ShouldBe(2);
        (await db.FoodNutrition.Select(f => f.UpdatedAt).Distinct().ToListAsync(Token)).ShouldBe([Now]); // unchanged rows keep their stamp
    }

    [Fact]
    public async Task Upsert_UsdaCountablePortions_AreIdempotent_AndAChangedOneIsReplacedInPlace()
    {
        async Task<UpsertCounts> UsdaAsync(decimal cloveGrams, DateTime at)
        {
            await using var db = database.CreateDbContext();
            return await NutritionSourceUpserter.UpsertAsync(
                db, UsdaParser.SrSource, [Food("1", 149m, "Garlic, raw", new ParsedPortion("3 cloves", Unit.Clove, 3m, cloveGrams, null), new ParsedPortion("1 bulb", Unit.Head, 1m, 40m, null))], at, false, Token);
        }

        var first = await UsdaAsync(9m, Now);
        var second = await UsdaAsync(9m, Now.AddDays(1));
        var changed = await UsdaAsync(10.5m, Now.AddDays(2));

        first.Inserted.ShouldBe(1);
        second.Updated.ShouldBe(0);
        second.Unchanged.ShouldBe(1);
        changed.Updated.ShouldBe(1);
        await using var db = database.CreateDbContext();
        (await db.FoodNutrition.CountAsync(Token)).ShouldBe(1);
        var portions = await db.FoodPortions.AsNoTracking().ToListAsync(Token);
        portions.Count.ShouldBe(2);
        portions.Single(p => p.Unit == Unit.Clove).GramWeight.ShouldBe(10.5m);
        portions.Single(p => p.Unit == Unit.Head).Amount.ShouldBe(1m);
    }

    [Fact]
    public async Task Upsert_AChangedValueOrPortion_UpdatesOnlyThatFood()
    {
        await UpsertAsync([Food("1", 345m, "Flour", new ParsedPortion("DL", Unit.Millilitre, 100m, 55m, 100m)), Food("2", 100m, "Egg")], Now);

        var counts = await UpsertAsync(
            [Food("1", 345m, "Flour", new ParsedPortion("DL", Unit.Millilitre, 100m, 56m, 100m)), Food("2", 100m, "Egg")],
            Now.AddDays(1));

        counts.Updated.ShouldBe(1);
        counts.Unchanged.ShouldBe(1);
        await using var db = database.CreateDbContext();
        var one = await db.FoodNutrition.Include(f => f.Portions).SingleAsync(f => f.SourceFoodId == "1", Token);
        one.Portions.Single().GramWeight.ShouldBe(56m);
        one.UpdatedAt.ShouldBe(Now.AddDays(1));
        (await db.FoodNutrition.SingleAsync(f => f.SourceFoodId == "2", Token)).UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Upsert_AFoodMissingFromTheSource_IsRetired_AndComesBackWhenItReturns()
    {
        await UpsertAsync([Food("1", 345m), Food("2", 100m, "Egg")], Now);

        var dropped = await UpsertAsync([Food("1", 345m)], Now.AddDays(1));
        await using (var db = database.CreateDbContext())
        {
            (await db.FoodNutrition.SingleAsync(f => f.SourceFoodId == "2", Token)).IsRetired.ShouldBeTrue();
            (await db.FoodNutrition.SingleAsync(f => f.SourceFoodId == "1", Token)).IsRetired.ShouldBeFalse();
        }

        var again = await UpsertAsync([Food("1", 345m)], Now.AddDays(2));
        var back = await UpsertAsync([Food("1", 345m), Food("2", 100m, "Egg")], Now.AddDays(3));

        dropped.Retired.ShouldBe(1);
        again.Retired.ShouldBe(0); // already retired: not counted twice
        back.Updated.ShouldBe(1);
        await using var read = database.CreateDbContext();
        (await read.FoodNutrition.SingleAsync(f => f.SourceFoodId == "2", Token)).IsRetired.ShouldBeFalse();
    }

    [Fact]
    public async Task Upsert_DryRun_ReportsTheCounts_WithoutWritingAFood()
    {
        var counts = await UpsertAsync([Food("1", 345m), Food("2", 100m, "Egg")], Now, dryRun: true);

        counts.Inserted.ShouldBe(2);
        await using var db = database.CreateDbContext();
        (await db.FoodNutrition.CountAsync(Token)).ShouldBe(0);
    }

    [Fact]
    public async Task Upsert_ValuesAreRoundedToTheColumnScale_SoARerunWithLongDecimalsIsANoOp()
    {
        var long1 = Food("1", 345.123456m);
        await UpsertAsync([long1], Now);

        var second = await UpsertAsync([long1], Now.AddDays(1));

        second.Unchanged.ShouldBe(1);
        await using var db = database.CreateDbContext();
        (await db.FoodNutrition.SingleAsync(Token)).EnergyKcal.ShouldBe(345.123m);
    }

    // ---------------------------------------------------------------- carbohydrate method check

    private const decimal Available = 20m;
    private const decimal Fibre = 8m;

    private async Task SeedFinelisAsync(int count)
    {
        await using var db = database.CreateDbContext();
        var source = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = Now };
        db.NutritionSources.Add(source);
        foreach (var (_, fineli, label) in CarbMethodCheck.Pairs.Take(count))
        {
            db.FoodNutrition.Add(new FoodNutrition
            {
                Source = source,
                SourceFoodId = fineli,
                CarbohydrateG = Available,
                FibreG = Fibre,
                ImportedAt = Now,
                UpdatedAt = Now,
                Names = [new FoodNutritionName { Lang = Language.En, Name = label }],
            });
        }

        await db.SaveChangesAsync(Token);
    }

    private static List<NcphaRow> Rows(int nearAvailable, int nearDifference)
    {
        var rows = new List<NcphaRow>();
        var index = 0;
        foreach (var (code, _, _) in CarbMethodCheck.Pairs)
        {
            var cho = index < nearAvailable ? 20.5m : index < nearAvailable + nearDifference ? 28m : 60m;
            var row = new NcphaRow { Group = 1, Code = code, NameBg = "x", NameEn = "x" };
            row.Values["Cho_g"] = cho;
            rows.Add(row);
            index++;
        }

        return rows;
    }

    private async Task<CarbMethodCheck> CheckAsync(IReadOnlyList<NcphaRow> rows, string packageFolder)
    {
        await using var db = database.CreateDbContext();
        return await CarbMethodCheck.RunAsync(db, rows, packageFolder, Token);
    }

    [Theory]
    [InlineData(18, 0, "Available")]
    [InlineData(12, 0, "Available")]
    [InlineData(11, 0, "None")]
    [InlineData(0, 18, "ByDifference")]
    [InlineData(0, 12, "ByDifference")]
    [InlineData(0, 10, "ByDifference")] // more near by-difference than near available, and at least 10
    [InlineData(0, 9, "None")]
    [InlineData(5, 10, "ByDifference")]
    [InlineData(9, 9, "None")] // near both ways equally: neither wins
    [InlineData(11, 7, "None")]
    [InlineData(0, 0, "None")]
    public async Task CarbMethod_Verdict_OnSyntheticPairs(int nearAvailable, int nearDifference, string expected)
    {
        await SeedFinelisAsync(CarbMethodCheck.Pairs.Count);
        using var folder = new TempDirectory();

        var check = await CheckAsync(Rows(nearAvailable, nearDifference), folder.Path);

        check.Verdict.ToString().ShouldBe(expected);
        check.NearAvailable.ShouldBe(nearAvailable);
        check.NearDifference.ShouldBe(nearDifference);
        check.Results.Count.ShouldBe(CarbMethodCheck.Pairs.Count);
        check.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task CarbMethod_UsesChocdfFromTheFullPackage_WhenItIsThere()
    {
        await SeedFinelisAsync(CarbMethodCheck.Pairs.Count);
        using var folder = new TempDirectory();
        var lines = new StringBuilder("FOODID;EUFDNAME;BESTLOC\n");
        foreach (var (_, fineli, _) in CarbMethodCheck.Pairs)
        {
            lines.Append(fineli).Append(";CHOCDF;40,5\n").Append(fineli).Append(";PROT;9\n");
        }

        File.WriteAllText(folder.File("component_value.csv"), lines.ToString(), Encoding.Latin1);
        var rows = Rows(0, 0);
        foreach (var row in rows)
        {
            row.Values["Cho_g"] = 40m;
        }

        var check = await CheckAsync(rows, folder.Path);

        // 40 is not near available + fibre (28), but it is near the package's own by-difference value (40.5).
        check.Results.ShouldAllBe(r => r.Difference == 40.5m && r.NearDifference && !r.NearAvailable);
        check.Verdict.ShouldBe(NcphaCarbMethod.ByDifference);
    }

    [Fact]
    public async Task CarbMethod_APairWithoutAFineliFoodOrANcphaRow_CountsAsNotNear()
    {
        await SeedFinelisAsync(11); // seven Fineli foods are missing
        using var folder = new TempDirectory();

        var check = await CheckAsync(Rows(18, 0), folder.Path);

        check.NearAvailable.ShouldBe(11);
        check.Verdict.ShouldBe(NcphaCarbMethod.None);
        check.Results.Count(r => r.FineliName == "(missing)").ShouldBe(7);

        var withoutRows = await CheckAsync(Rows(18, 0).Skip(7).ToList(), folder.Path);
        withoutRows.NearAvailable.ShouldBe(4); // only pairs 7 to 10 have both sides
    }

    [Fact]
    public void CarbMethod_ThePairsAreFixedBySourceIds()
    {
        CarbMethodCheck.Pairs.Count.ShouldBe(18);
        CarbMethodCheck.Pairs.Select(p => p.Ncpha).Distinct().Count().ShouldBe(18);
        CarbMethodCheck.Pairs.Select(p => p.Fineli).Distinct().Count().ShouldBe(18);
    }
}
