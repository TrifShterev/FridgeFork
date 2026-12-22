using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary><c>compare-labels</c>: report only, over the fake provider and stub classifiers. Zero real calls.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CompareLabelsStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private const string Slug = "openai/gpt-6-luna-pro";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static FakeGeminiClient Gemini() =>
        new(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()));

    private static AiRouteModel PriceModel => new(null, Slug, true, false);

    private async Task<(int Code, string Log)> CompareAsync(PinnedLabelClassifiers classifiers)
    {
        await using var db = database.CreateDbContext();
        using var log = new StringWriter();
        var code = await new CompareLabelsStage(classifiers, log).RunAsync(db, _temp.Path, Token);
        return (code, log.ToString());
    }

    private async Task<Guid> AddProductAsync(string externalId, YieldGroup? group = null, LabelSource? source = null)
    {
        await using var db = database.CreateDbContext();
        var product = Product(externalId, bg: "домат", en: "Tomato");
        product.Category = ProductCategory.MeatAndFish; // no rule places a "tomato" in this category
        db.Products.Add(product);
        var profile = Profile(product.Id, null, NutritionMatchStatus.Unmatched, null);
        profile.YieldGroup = group;
        profile.YieldGroupSource = source;
        profile.YieldGroupConfidence = source is null ? null : LabelConfidence.High;
        db.ProductNutritionProfiles.Add(profile);
        await db.SaveChangesAsync(Token);
        return product.Id;
    }

    private async Task<Guid> AddRecipeAsync(
        string externalId, NutritionStatus status = NutritionStatus.High, DishType? type = null, LabelSource? source = null, Guid? productId = null)
    {
        await using var db = database.CreateDbContext();
        var recipe = new Recipe
        {
            Id = Guid.NewGuid(),
            Slug = externalId,
            ExternalId = externalId,
            BaseServings = 4,
            Course = Course.Main,
            SourceCategory = "misc",
            DishType = type,
            DishTypeSource = source,
            DishTypeConfidence = source is null ? null : LabelConfidence.High,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        recipe.Translations.Add(new RecipeTranslation { Lang = Language.Bg, Title = "Нещо вкусно " + externalId, Status = TranslationStatus.Source });
        recipe.Translations.Add(new RecipeTranslation { Lang = Language.En, Title = "Something " + externalId, Status = TranslationStatus.Reviewed });
        var step = new RecipeStep { Id = Guid.NewGuid(), Order = 1 };
        step.Translations.Add(new RecipeStepTranslation { Lang = Language.Bg, Text = "Загрейте и сервирайте." });
        step.Translations.Add(new RecipeStepTranslation { Lang = Language.En, Text = "Warm and serve." });
        recipe.Steps.Add(step);
        if (productId is { } id)
        {
            recipe.Ingredients.Add(new RecipeIngredient { ProductId = id, Position = 1, Quantity = Quantity.Of(1, Unit.Piece) });
        }

        db.Recipes.Add(recipe);
        db.RecipeNutrition.Add(new RecipeNutrition
        {
            RecipeId = recipe.Id,
            CalcVersion = 4,
            InputHash = new byte[32],
            Status = status,
            BaseServings = 4,
            CalculatedAt = Now,
        });
        await db.SaveChangesAsync(Token);
        return recipe.Id;
    }

    private async Task<string> LabelSnapshotAsync()
    {
        await using var db = database.CreateDbContext();
        var recipes = await db.Recipes.AsNoTracking().OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.DishType, r.DishTypeSource, r.DishTypeConfidence, r.UpdatedAt }).ToListAsync(Token);
        var profiles = await db.ProductNutritionProfiles.AsNoTracking().OrderBy(p => p.ProductId)
            .Select(p => new { p.ProductId, p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence, p.UpdatedAt }).ToListAsync(Token);
        var stale = await db.RecipeNutrition.AsNoTracking().CountAsync(n => n.IsStale, Token);
        return JsonSerializer.Serialize(new { recipes, profiles, stale });
    }

    private string Report(string name) => File.ReadAllText(Path.Combine(_temp.Path, name));

    private static List<string> FirstColumn(string csv) =>
        csv.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split(',')[0]).Order().ToList();

    [Fact]
    public async Task Compare_WithAPinnedSlugOnTheFake_WritesReports_AndNoLabel_AndItsReportsCanBeApplied()
    {
        var product = await AddProductAsync("ai", YieldGroup.Eggs, LabelSource.Ai);
        await AddRecipeAsync("open", productId: product);
        await AddRecipeAsync("labelled", type: DishType.Cake, source: LabelSource.Ai);
        var before = await LabelSnapshotAsync();
        await using var services = new ServiceCollection().BuildServiceProvider();
        var classifiers = await new LabelClassifierPinning(
            Gemini(), Options.Create(new AiOptions()), services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System)
            .CreateAsync(Slug, Token);

        var (code, _) = await CompareAsync(classifiers);

        code.ShouldBe(0);
        (await LabelSnapshotAsync()).ShouldBe(before);
        Report("summary.txt").ShouldContain("stopped early: no");
        FirstColumn(Report("labels-dish-types.csv")).ShouldBe(["labelled", "open"]);
        FirstColumn(Report("labels-yield-groups.csv")).ShouldBe(["ai"]);

        // The reports are the input of apply-label-consensus.
        await using var db = database.CreateDbContext();
        using var log = new StringWriter();
        (await new ApplyLabelConsensusStage(log).RunAsync(db, _temp.Path, dryRun: true, Token)).ShouldBe(0);
        log.ToString().ShouldContain("0 unmatched or duplicate ExternalId");
    }

    [Fact]
    public async Task Compare_SendsOnlyAiOrUnlabelledItems_AndOnlyHighOrMediumRecipes()
    {
        var open = await AddProductAsync("p-open");
        var ai = await AddProductAsync("p-ai", YieldGroup.Eggs, LabelSource.Ai);
        await AddProductAsync("p-rule", YieldGroup.Oats, LabelSource.Rule);
        await AddProductAsync("p-admin", YieldGroup.Fish, LabelSource.Admin);
        var high = await AddRecipeAsync("high");
        var medium = await AddRecipeAsync("medium", NutritionStatus.Medium, DishType.Cake, LabelSource.Ai);
        await AddRecipeAsync("low", NutritionStatus.Low);
        await AddRecipeAsync("unavailable", NutritionStatus.Unavailable);
        await AddRecipeAsync("rule", type: DishType.Soup, source: LabelSource.Rule);
        await AddRecipeAsync("admin", type: DishType.Cake, source: LabelSource.Admin);
        var dishes = new StubDishes();
        var groups = new StubGroups();

        (await CompareAsync(new PinnedLabelClassifiers(Slug, dishes, groups, PriceModel))).Code.ShouldBe(0);

        dishes.Inputs.Select(i => i.Key).ShouldBe([high.ToString("D"), medium.ToString("D")], ignoreOrder: true);
        groups.Inputs.Select(i => i.Key).ShouldBe([open.ToString("D"), ai.ToString("D")], ignoreOrder: true);
    }

    [Fact]
    public async Task Compare_SendsTheSameInputsAsTheClassifyStages()
    {
        var first = await AddProductAsync("p1");
        var second = await AddProductAsync("p2");
        await AddRecipeAsync("r1", productId: first);
        await AddRecipeAsync("r2", NutritionStatus.Medium, productId: second);
        await AddRecipeAsync("r3", NutritionStatus.Medium, productId: first);
        var compareDishes = new StubDishes();
        var compareGroups = new StubGroups();
        await CompareAsync(new PinnedLabelClassifiers(Slug, compareDishes, compareGroups, PriceModel));

        // Dish types first: the stubs answer nothing, so neither stage changes what the other sees.
        var stageDishes = new StubDishes();
        var stageGroups = new StubGroups();
        await using (var db = database.CreateDbContext())
        {
            using var log = new StringWriter();
            await new DishTypeStage(new Staging(_temp.Path), stageDishes, log).RunAsync(db, ai: true, highMediumOnly: true, dryRun: false, Token);
        }

        await using (var db = database.CreateDbContext())
        {
            using var log = new StringWriter();
            await new YieldGroupStage(new Staging(_temp.Path), stageGroups, log).RunAsync(db, ai: true, dryRun: false, Token);
        }

        compareDishes.Inputs.Count.ShouldBe(3);
        compareDishes.Inputs.ShouldAllBe(i => i.Steps.Count == 1);
        compareGroups.Inputs.Count.ShouldBe(2);
        JsonSerializer.Serialize(compareDishes.Inputs).ShouldBe(JsonSerializer.Serialize(stageDishes.Inputs));
        JsonSerializer.Serialize(compareGroups.Inputs).ShouldBe(JsonSerializer.Serialize(stageGroups.Inputs));
    }

    private async Task AddRecipesAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await AddRecipeAsync($"r{i:D3}");
        }
    }

    [Fact]
    public async Task Compare_StopsAfterThreeFailedSlicesInARow_AndStillWritesTheReports()
    {
        await AddRecipesAsync(151); // four slices of 50
        var dishes = new StubDishes { Fail = _ => true };

        var (code, _) = await CompareAsync(new PinnedLabelClassifiers(Slug, dishes, new StubGroups(), PriceModel));

        code.ShouldBe(1);
        dishes.Calls.ShouldBe(3);
        Report("summary.txt").ShouldContain("stopped early: 3 slices in a row failed");
        var rows = Report("labels-dish-types.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        rows.Count.ShouldBe(151);
        rows.Count(r => r.Contains(",FAILED,", StringComparison.Ordinal)).ShouldBe(150);
        rows.Count(r => r.Contains(",NOT-SENT,", StringComparison.Ordinal)).ShouldBe(1);
        File.Exists(Path.Combine(_temp.Path, "labels-yield-groups.csv")).ShouldBeTrue();
    }

    [Fact]
    public async Task Compare_ASuccessResetsTheFailureCount()
    {
        await AddRecipesAsync(201); // five slices
        var dishes = new StubDishes { Fail = call => call != 3 };

        var (code, _) = await CompareAsync(new PinnedLabelClassifiers(Slug, dishes, new StubGroups(), PriceModel));

        code.ShouldBe(0);
        dishes.Calls.ShouldBe(5);
    }

    [Theory]
    [InlineData("2.50", 3)] // 2.50, 5.00 (not above the ceiling), 7.50
    [InlineData("5.01", 1)]
    public async Task Compare_StopsAboveFiveDollars_AndStillWritesTheReports(string costPerCall, int calls)
    {
        await AddRecipesAsync(151);
        var dishes = new StubDishes { CostPerCall = decimal.Parse(costPerCall, System.Globalization.CultureInfo.InvariantCulture) };

        var (code, _) = await CompareAsync(new PinnedLabelClassifiers(Slug, dishes, new StubGroups(), PriceModel));

        code.ShouldBe(1);
        dishes.Calls.ShouldBe(calls);
        Report("summary.txt").ShouldContain("stopped early: cost ceiling USD 5.00 passed");
        File.Exists(Path.Combine(_temp.Path, "labels-dish-types.csv")).ShouldBeTrue();
        File.Exists(Path.Combine(_temp.Path, "labels-yield-groups.csv")).ShouldBeTrue();
    }

    /// <summary>Records what it is sent and answers nothing; can fail a call or charge for it.</summary>
    private sealed class StubDishes : IDishTypeClassifier
    {
        public List<DishTypeInput> Inputs { get; } = [];

        public int Calls { get; private set; }

        public Func<int, bool> Fail { get; init; } = _ => false;

        public decimal? CostPerCall { get; init; }

        public Task<AiBatchResult<DishTypeLabel>> ClassifyAsync(IReadOnlyList<DishTypeInput> recipes, CancellationToken cancellationToken = default)
        {
            Calls++;
            Inputs.AddRange(recipes);
            return Fail(Calls)
                ? throw new AiClientException("provider down")
                : Task.FromResult(new AiBatchResult<DishTypeLabel>([], [], new AiUsage(1, 10, 10, CostPerCall)));
        }

        public Task<BatchTranslationTicket> SubmitAsync(DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<DishTypeLabel>> PollAsync(string batchId, DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubGroups : IYieldGroupClassifier
    {
        public List<YieldGroupInput> Inputs { get; } = [];

        public Task<AiBatchResult<YieldGroupLabel>> ClassifyAsync(IReadOnlyList<YieldGroupInput> products, CancellationToken cancellationToken = default)
        {
            Inputs.AddRange(products);
            return Task.FromResult(new AiBatchResult<YieldGroupLabel>([], [], AiUsage.Zero));
        }

        public Task<BatchTranslationTicket> SubmitAsync(YieldGroupBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<YieldGroupLabel>> PollAsync(string batchId, YieldGroupBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
