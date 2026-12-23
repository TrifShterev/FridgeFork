using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary><c>apply-label-consensus</c>: the two compare-labels reports applied to the database.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class LabelConsensusStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private const string DishHeader = "externalId,title,course,category,gemmaType,gemmaConfidence,gptType,gptConfidence,agree,steps";
    private const string YieldHeader = "externalId,nameBg,nameEn,category,gemmaGroup,gemmaConfidence,gptGroup,gptConfidence,agree";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string DishRow(string id, string gemma, string gemmaConfidence, string gpt, string gptConfidence, string title = "t", string steps = "s") =>
        YieldGroupStage.ReportCsv.Row(id, title, "Main", "c", gemma, gemmaConfidence, gpt, gptConfidence, "", steps);

    private static string YieldRow(string id, string gpt, string confidence) =>
        YieldGroupStage.ReportCsv.Row(id, "bg", "en", "Pantry", "", "", gpt, confidence, "");

    private void WriteReports(IEnumerable<string> dishRows, IEnumerable<string> yieldRows, string dishHeader = DishHeader, string yieldHeader = YieldHeader)
    {
        var bom = new UTF8Encoding(true);
        File.WriteAllText(Path.Combine(_temp.Path, "labels-dish-types.csv"), dishHeader + "\n" + string.Concat(dishRows), bom);
        File.WriteAllText(Path.Combine(_temp.Path, "labels-yield-groups.csv"), yieldHeader + "\n" + string.Concat(yieldRows), bom);
    }

    private async Task<string> ApplyAsync(bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        using var log = new StringWriter();
        (await new ApplyLabelConsensusStage(log).RunAsync(db, _temp.Path, dryRun, Token)).ShouldBe(0);
        return log.ToString();
    }

    private async Task AddRecipeAsync(string externalId, DishType? type = null, LabelSource? source = null, LabelConfidence confidence = LabelConfidence.High)
    {
        await using var db = database.CreateDbContext();
        var recipe = new Recipe
        {
            Id = Guid.NewGuid(),
            Slug = externalId,
            ExternalId = externalId,
            BaseServings = 4,
            DishType = type,
            DishTypeSource = source,
            DishTypeConfidence = source is null ? null : confidence,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        recipe.Translations.Add(new RecipeTranslation { Lang = Language.Bg, Title = externalId, Status = TranslationStatus.Source });
        db.Recipes.Add(recipe);
        db.RecipeNutrition.Add(new RecipeNutrition
        {
            RecipeId = recipe.Id,
            CalcVersion = 4,
            InputHash = new byte[32],
            Status = NutritionStatus.High,
            BaseServings = 4,
            CalculatedAt = Now,
        });
        await db.SaveChangesAsync(Token);
    }

    private async Task AddProductAsync(string externalId, YieldGroup? group = null, LabelSource? source = null, LabelConfidence confidence = LabelConfidence.High)
    {
        await using var db = database.CreateDbContext();
        var product = Product(externalId, bg: externalId);
        product.Category = ProductCategory.Pantry;
        db.Products.Add(product);
        var profile = Profile(product.Id, null, NutritionMatchStatus.Unmatched, null);
        profile.YieldGroup = group;
        profile.YieldGroupSource = source;
        profile.YieldGroupConfidence = source is null ? null : confidence;
        db.ProductNutritionProfiles.Add(profile);
        await db.SaveChangesAsync(Token);
    }

    private async Task<Dictionary<string, (DishType?, LabelSource?, LabelConfidence?)>> RecipeLabelsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.AsNoTracking()
            .ToDictionaryAsync(r => r.ExternalId!, r => ValueTuple.Create(r.DishType, r.DishTypeSource, r.DishTypeConfidence), Token);
    }

    private async Task<Dictionary<string, (YieldGroup?, LabelSource?, LabelConfidence?)>> ProductLabelsAsync()
    {
        await using var db = database.CreateDbContext();
        return (await (from p in db.ProductNutritionProfiles.AsNoTracking()
                       join x in db.Products.AsNoTracking() on p.ProductId equals x.Id
                       select new { x.ExternalId, p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence }).ToListAsync(Token))
            .ToDictionary(p => p.ExternalId!, p => (p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence));
    }

    private async Task SeedMixedAsync()
    {
        await AddRecipeAsync("agree", DishType.Soup, LabelSource.Ai, LabelConfidence.Low);
        await AddRecipeAsync("disagree");
        await AddRecipeAsync("gptfail", DishType.Jam, LabelSource.Ai);
        await AddRecipeAsync("gptonly");
        await AddRecipeAsync("neither");
        await AddRecipeAsync("rule", DishType.Soup, LabelSource.Rule);
        await AddRecipeAsync("admin", DishType.Cake, LabelSource.Admin);

        await AddProductAsync("high");
        await AddProductAsync("low", YieldGroup.Eggs, LabelSource.Ai);
        await AddProductAsync("unknown", YieldGroup.Pasta, LabelSource.Ai, LabelConfidence.Low);
        await AddProductAsync("failed");
        await AddProductAsync("rule", YieldGroup.Oats, LabelSource.Rule);
        await AddProductAsync("admin", YieldGroup.Fish, LabelSource.Admin);

        WriteReports(
            [
                DishRow("agree", "Soup", "High", "Soup", "High"),
                DishRow("disagree", "Cake", "High", "Bread", "High"),
                DishRow("gptfail", "Jam", "High", "FAILED", ""),
                DishRow("gptonly", "", "", "Pizza", "High"),
                DishRow("neither", "", "", "unknown", "Low"),
                DishRow("rule", "Cake", "High", "Cake", "High"),
                DishRow("admin", "Bread", "High", "Bread", "High"),
                DishRow("agree", "Cake", "High", "Cake", "High"),
                DishRow("nope", "Cake", "High", "Cake", "High"),
            ],
            [
                YieldRow("high", "Rice", "High"),
                YieldRow("low", "Fish", "Low"),
                YieldRow("unknown", "unknown", "Low"),
                YieldRow("failed", "FAILED", ""),
                YieldRow("rule", "Rice", "High"),
                YieldRow("admin", "Rice", "High"),
                YieldRow("high", "Barley", "High"),
                YieldRow("nope", "Rice", "High"),
            ]);
    }

    [Fact]
    public async Task Apply_WritesOnlyEmptyAndAiLabels_AndSkipsUnmatchedAndDuplicateIds()
    {
        await SeedMixedAsync();

        var log = await ApplyAsync();

        var recipes = await RecipeLabelsAsync();
        recipes["agree"].ShouldBe((DishType.Soup, LabelSource.Ai, LabelConfidence.High));
        recipes["disagree"].ShouldBe((DishType.Cake, LabelSource.Ai, LabelConfidence.Low));
        recipes["gptfail"].ShouldBe((DishType.Jam, LabelSource.Ai, LabelConfidence.Low));
        recipes["gptonly"].ShouldBe((DishType.Pizza, LabelSource.Ai, LabelConfidence.Low));
        recipes["neither"].ShouldBe((null, null, null));
        recipes["rule"].ShouldBe((DishType.Soup, LabelSource.Rule, LabelConfidence.High));
        recipes["admin"].ShouldBe((DishType.Cake, LabelSource.Admin, LabelConfidence.High));

        var products = await ProductLabelsAsync();
        products["high"].ShouldBe((YieldGroup.Rice, LabelSource.Ai, LabelConfidence.High));
        products["low"].ShouldBe((YieldGroup.Eggs, LabelSource.Ai, LabelConfidence.High));
        products["unknown"].ShouldBe((YieldGroup.Pasta, LabelSource.Ai, LabelConfidence.Low));
        products["failed"].ShouldBe((null, null, null));
        products["rule"].ShouldBe((YieldGroup.Oats, LabelSource.Rule, LabelConfidence.High));
        products["admin"].ShouldBe((YieldGroup.Fish, LabelSource.Admin, LabelConfidence.High));

        log.ShouldContain("Recipes (dish type): 9 report rows; skipped 2 with a Rule or Admin label, 2 unmatched or duplicate ExternalId.");
        log.ShouldContain("Products (yield group): 8 report rows; skipped 2 with a Rule or Admin label, 2 unmatched or duplicate ExternalId.");
        log.ShouldContain("Changed 4 recipes and 1 profiles");
    }

    [Fact]
    public async Task DryRun_WritesNothing()
    {
        await SeedMixedAsync();
        var recipes = await RecipeLabelsAsync();
        var products = await ProductLabelsAsync();

        var log = await ApplyAsync(dryRun: true);

        log.ShouldContain("Dry run: would change 4 recipes and 1 profiles. Nothing written.");
        (await RecipeLabelsAsync()).ShouldBe(recipes, ignoreOrder: true);
        (await ProductLabelsAsync()).ShouldBe(products, ignoreOrder: true);
    }

    [Fact]
    public async Task ASecondApply_ChangesNothing_AndNoTimestampOrStalenessIsTouched()
    {
        await SeedMixedAsync();
        await ApplyAsync();

        var log = await ApplyAsync();

        log.ShouldContain("Changed 0 recipes and 0 profiles");
        await using var db = database.CreateDbContext();
        (await db.Recipes.AsNoTracking().Select(r => r.UpdatedAt).ToListAsync(Token)).ShouldAllBe(t => t == Now);
        (await db.ProductNutritionProfiles.AsNoTracking().Select(p => p.UpdatedAt).ToListAsync(Token)).ShouldAllBe(t => t == Now);
        (await db.RecipeNutrition.AsNoTracking().CountAsync(n => n.IsStale, Token)).ShouldBe(0);
    }

    [Theory]
    [InlineData("missing-column")]
    [InlineData("wrong-cell-count")]
    [InlineData("unknown-dish-type")]
    [InlineData("unknown-yield-group")]
    public async Task ABadReport_ThrowsBeforeAnyWrite(string fault)
    {
        await AddRecipeAsync("a");
        await AddRecipeAsync("b");
        await AddProductAsync("p");
        List<string> dishes = [DishRow("a", "Cake", "High", "Cake", "High"), DishRow("b", "Cake", "High", "Cake", "High")];
        List<string> groups = [YieldRow("p", "Rice", "High")];
        var yieldHeader = YieldHeader;
        switch (fault)
        {
            case "missing-column":
                yieldHeader = YieldHeader.Replace("gptGroup", "other", StringComparison.Ordinal);
                break;
            case "wrong-cell-count":
                groups.Add("p,too,short\n");
                break;
            case "unknown-dish-type":
                dishes[1] = DishRow("b", "Cake", "High", "Casserole", "High");
                break;
            default:
                groups[0] = YieldRow("p", "Gravel", "High");
                break;
        }

        WriteReports(dishes, groups, yieldHeader: yieldHeader);

        await Should.ThrowAsync<InvalidDataException>(() => ApplyAsync());

        (await RecipeLabelsAsync()).Values.ShouldAllBe(l => l.Item1 == null);
        (await ProductLabelsAsync())["p"].ShouldBe((null, null, null));
    }

    [Fact]
    public async Task APartialReport_LeavesNotSentItemsUnchanged_CountsThem_AndAppliesTheOtherRows()
    {
        await AddRecipeAsync("never-asked", DishType.Jam, LabelSource.Ai);
        await AddRecipeAsync("never-asked-empty");
        await AddRecipeAsync("asked");
        await AddProductAsync("never-asked", YieldGroup.Eggs, LabelSource.Ai);
        await AddProductAsync("asked");
        WriteReports(
            [
                DishRow("never-asked", "Jam", "High", "NOT-SENT", ""),
                DishRow("never-asked-empty", "Cake", "High", "NOT-SENT", ""),
                DishRow("asked", "Bread", "High", "Bread", "High"),
            ],
            [YieldRow("never-asked", "NOT-SENT", ""), YieldRow("asked", "Rice", "High")]);

        var log = await ApplyAsync();

        var recipes = await RecipeLabelsAsync();
        recipes["never-asked"].ShouldBe((DishType.Jam, LabelSource.Ai, LabelConfidence.High));
        recipes["never-asked-empty"].ShouldBe((null, null, null));
        recipes["asked"].ShouldBe((DishType.Bread, LabelSource.Ai, LabelConfidence.High));
        var products = await ProductLabelsAsync();
        products["never-asked"].ShouldBe((YieldGroup.Eggs, LabelSource.Ai, LabelConfidence.High));
        products["asked"].ShouldBe((YieldGroup.Rice, LabelSource.Ai, LabelConfidence.High));
        log.ShouldContain($"  {"NotSent",-14} {2,6} items, {0,6} to change"); // recipes
        log.ShouldContain($"  {"NotSent",-14} {1,6} items, {0,6} to change"); // products
        log.ShouldContain("Changed 1 recipes and 1 profiles");
    }

    [Theory]
    [InlineData("stopped early: cost ceiling USD 5.00 passed (USD 5.0100)", true)]
    [InlineData("stopped early: no", false)]
    [InlineData(null, false)]
    public async Task ASummaryThatSaysTheRunStoppedEarly_PrintsAWarning_AndTheReportIsStillApplied(string? summaryLine, bool warns)
    {
        await AddRecipeAsync("a");
        WriteReports([DishRow("a", "Cake", "High", "Cake", "High")], []);
        if (summaryLine is not null)
        {
            File.WriteAllText(Path.Combine(_temp.Path, "summary.txt"), "compare-labels, model m\n" + summaryLine + "\n", new UTF8Encoding(true));
        }

        var log = await ApplyAsync();

        log.Contains("WARNING: compare-labels stopped early", StringComparison.Ordinal).ShouldBe(warns);
        if (warns)
        {
            log.ShouldContain("(cost ceiling USD 5.00 passed (USD 5.0100))");
        }

        (await RecipeLabelsAsync())["a"].ShouldBe((DishType.Cake, LabelSource.Ai, LabelConfidence.High));
    }

    [Fact]
    public async Task NotSentInAGemmaColumn_ThrowsBeforeAnyWrite()
    {
        await AddRecipeAsync("a");
        await AddRecipeAsync("b");
        await AddProductAsync("p");
        WriteReports(
            [DishRow("a", "Cake", "High", "Cake", "High"), DishRow("b", "NOT-SENT", "", "Cake", "High")],
            [YieldRow("p", "Rice", "High")]);

        await Should.ThrowAsync<InvalidDataException>(() => ApplyAsync());

        (await RecipeLabelsAsync()).Values.ShouldAllBe(l => l.Item1 == null);
        (await ProductLabelsAsync())["p"].ShouldBe((null, null, null));
    }

    [Fact]
    public async Task ABomAndQuotedMultiLineCells_AreParsed()
    {
        await AddRecipeAsync("a");
        await AddRecipeAsync("b");
        WriteReports(
            [
                DishRow("a", "Cake", "High", "Cake", "High", title: "Cake, \"the best\"", steps: "one,\r\ntwo\nthree \"x\""),
                DishRow("b", "Bread", "High", "Bread", "High"),
            ],
            []);
        File.ReadAllBytes(Path.Combine(_temp.Path, "labels-dish-types.csv"))[..3].ShouldBe(Encoding.UTF8.GetPreamble());

        await ApplyAsync();

        var recipes = await RecipeLabelsAsync();
        recipes["a"].ShouldBe((DishType.Cake, LabelSource.Ai, LabelConfidence.High));
        recipes["b"].ShouldBe((DishType.Bread, LabelSource.Ai, LabelConfidence.High));
    }
}
