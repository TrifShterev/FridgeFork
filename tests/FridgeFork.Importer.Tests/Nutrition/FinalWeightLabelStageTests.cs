using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>
/// <c>classify-yield-groups</c>, <c>classify-dish-types</c> and the export/import of their labels (final-weight plan E2).
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class FinalWeightLabelStageTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Later = Now.AddHours(1);

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static FakeGeminiClient Gemini() =>
        new(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()));

    private async Task<(int Code, string Log)> GroupsAsync(bool ai = false, bool dryRun = false, IYieldGroupClassifier? classifier = null)
    {
        var gemini = Gemini();
        await using var db = database.CreateDbContext();
        using var log = new StringWriter();
        var stage = new YieldGroupStage(new Staging(_temp.Path), classifier ?? new YieldGroupClassifier(gemini, new FakeAiBatchClient(gemini)), log);
        var code = await stage.RunAsync(db, ai, dryRun, Token);
        return (code, log.ToString());
    }

    private async Task<string> DishesAsync(bool ai = false, bool dryRun = false, IDishTypeClassifier? classifier = null, bool highMediumOnly = false)
    {
        var gemini = Gemini();
        await using var db = database.CreateDbContext();
        using var log = new StringWriter();
        var stage = new DishTypeStage(new Staging(_temp.Path), classifier ?? new DishTypeClassifier(gemini, new FakeAiBatchClient(gemini)), log);
        (await stage.RunAsync(db, ai, highMediumOnly, dryRun, Token)).ShouldBe(0);
        return log.ToString();
    }

    private async Task<Guid> AddProductAsync(
        string externalId, string bg, string en, ProductCategory category, YieldGroup? group = null, LabelSource? source = null)
    {
        await using var db = database.CreateDbContext();
        var product = Product(externalId, bg: bg, en: en);
        product.Category = category;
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
        string externalId, string title, DishType? dishType = null, LabelSource? source = null, string? step = null,
        NutritionStatus status = NutritionStatus.High)
    {
        await using var db = database.CreateDbContext();
        var recipe = new Recipe
        {
            Id = Guid.NewGuid(),
            Slug = externalId,
            ExternalId = externalId,
            BaseServings = 4,
            Course = Course.Main,
            DishType = dishType,
            DishTypeSource = source,
            DishTypeConfidence = source is null ? null : LabelConfidence.High,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        recipe.Translations.Add(new RecipeTranslation { Lang = Domain.Common.Language.Bg, Title = title, Status = Domain.Common.TranslationStatus.Source });
        if (step is not null)
        {
            var recipeStep = new RecipeStep { Id = Guid.NewGuid(), Order = 1 };
            recipeStep.Translations.Add(new RecipeStepTranslation { Lang = Domain.Common.Language.Bg, Text = step });
            recipe.Steps.Add(recipeStep);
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

    private async Task<ProductNutritionProfile> ProfileAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await ProfileOfAsync(db, id, Token);
    }

    private async Task<Recipe> RecipeAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.AsNoTracking().SingleAsync(r => r.Id == id, Token);
    }

    private async Task<RecipeNutrition> NutritionAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == id, Token);
    }

    // ---------------------------------------------------------------- classify verbs

    [Fact]
    public async Task ClassifyVerbs_SetLabels_WithoutTouchingTimestampsOrStaleness_AndASecondRunChangesNothing()
    {
        var mince = await AddProductAsync("mince", "кайма", "Minced meat", ProductCategory.MeatAndFish);
        var admin = await AddProductAsync("admin", "кайма", "Minced meat", ProductCategory.MeatAndFish, YieldGroup.Eggs, LabelSource.Admin);
        var soup = await AddRecipeAsync("soup", "Пилешка супа");
        var adminRecipe = await AddRecipeAsync("adminsoup", "Боб супа", DishType.Cake, LabelSource.Admin);

        await GroupsAsync();
        await DishesAsync();

        var profile = await ProfileAsync(mince);
        (profile.YieldGroup, profile.YieldGroupSource).ShouldBe((YieldGroup.MincedMeat, LabelSource.Rule));
        profile.UpdatedAt.ShouldBe(Now);
        (await ProfileAsync(admin)).YieldGroup.ShouldBe(YieldGroup.Eggs);
        var recipe = await RecipeAsync(soup);
        (recipe.DishType, recipe.DishTypeSource).ShouldBe((DishType.Soup, LabelSource.Rule));
        recipe.UpdatedAt.ShouldBe(Now);
        (await NutritionAsync(soup)).IsStale.ShouldBeFalse();
        (await RecipeAsync(adminRecipe)).DishType.ShouldBe(DishType.Cake);

        (await GroupsAsync()).Log.ShouldContain("Rules: 0 profiles changed");
        (await DishesAsync()).ShouldContain("Rules: 0 recipes changed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClassifyYieldGroups_GivesMeal_AndKeepsAnAdminGroup(bool ai)
    {
        var rule = await AddProductAsync("rule", "царевично брашно", "Cornmeal", ProductCategory.Pantry, YieldGroup.NoChange, LabelSource.Rule);
        var admin = await AddProductAsync("admin", "царевичен грис", "Semolina", ProductCategory.Pantry, YieldGroup.NoChange, LabelSource.Admin);

        (await GroupsAsync(ai)).Code.ShouldBe(0);

        var relabelled = await ProfileAsync(rule);
        (relabelled.YieldGroup, relabelled.YieldGroupSource).ShouldBe((YieldGroup.Meal, LabelSource.Rule));
        var kept = await ProfileAsync(admin);
        (kept.YieldGroup, kept.YieldGroupSource).ShouldBe((YieldGroup.NoChange, LabelSource.Admin));
    }

    [Fact]
    public async Task DryRun_WritesNothing_ButAReport()
    {
        var mince = await AddProductAsync("mince", "кайма", "Minced meat", ProductCategory.MeatAndFish);
        var soup = await AddRecipeAsync("soup", "Пилешка супа");

        await GroupsAsync(ai: true, dryRun: true);
        await DishesAsync(ai: true, dryRun: true);

        (await ProfileAsync(mince)).YieldGroup.ShouldBeNull();
        (await RecipeAsync(soup)).DishType.ShouldBeNull();
        File.Exists(Path.Combine(_temp.Path, "classify-yield-groups.csv")).ShouldBeTrue();
        File.Exists(Path.Combine(_temp.Path, "classify-dish-types.csv")).ShouldBeTrue();
    }

    [Fact]
    public async Task Ai_SavesSliceBySlice_AndAResumeSkipsLabelledRows()
    {
        // The rules cannot place a meat product called "tomato"; the fake can. One more than a slice of 500.
        await using (var db = database.CreateDbContext())
        {
            for (var i = 0; i < 501; i++)
            {
                var product = Product($"p{i:D3}", bg: "домат", en: "Tomato");
                product.Category = ProductCategory.MeatAndFish;
                db.Products.Add(product);
                db.ProductNutritionProfiles.Add(Profile(product.Id, null, NutritionMatchStatus.Unmatched, null));
            }

            await db.SaveChangesAsync(Token);
        }

        var gemini = Gemini();
        var real = new YieldGroupClassifier(gemini, new FakeAiBatchClient(gemini));
        var first = new BudgetedClassifier(real, callsAllowed: 1);

        var stopped = await GroupsAsync(ai: true, classifier: first);

        stopped.Code.ShouldBe(1);
        await using (var db = database.CreateDbContext())
        {
            (await db.ProductNutritionProfiles.CountAsync(p => p.YieldGroupSource == LabelSource.Ai, Token)).ShouldBe(500);
        }

        var second = new BudgetedClassifier(real, callsAllowed: 10);

        (await GroupsAsync(ai: true, classifier: second)).Code.ShouldBe(0);

        second.Sizes.ShouldBe([1]);
        await using var check = database.CreateDbContext();
        (await check.ProductNutritionProfiles.CountAsync(
            p => p.YieldGroup == YieldGroup.FruitVegetables && p.YieldGroupSource == LabelSource.Ai, Token)).ShouldBe(501);
    }

    [Fact]
    public async Task Ai_LabelsOnlyUnsureRecipes()
    {
        // No rule fires for a title with "heat without method"; the fake reads "bread" from nothing, "печ" from the step.
        var unsure = await AddRecipeAsync("unsure", "Нещо вкусно", step: "Загрейте и сервирайте.");
        var soup = await AddRecipeAsync("soup", "Пилешка супа");
        var counting = new CountingDishes();

        await DishesAsync(ai: true, classifier: counting);

        counting.Keys.ShouldBe([unsure.ToString("D")]);
        (await RecipeAsync(unsure)).ShouldSatisfyAllConditions(
            r => r.DishType.ShouldBe(DishType.Oven),
            r => r.DishTypeSource.ShouldBe(LabelSource.Ai),
            r => r.DishTypeConfidence.ShouldBe(LabelConfidence.High));
        (await RecipeAsync(soup)).DishTypeSource.ShouldBe(LabelSource.Rule);

        var again = new CountingDishes();
        await DishesAsync(ai: true, classifier: again);
        again.Keys.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Ai_ScopeHighMedium_SendsOnlyRecipesWithHighOrMediumNutrition_AndMarksNothingStale(bool highMediumOnly, int sent)
    {
        // The rules leave a boil with nothing to drain unsure; the fake reads the method word.
        var high = await AddRecipeAsync("high", "Нещо вкусно", step: "Да се вари 10 минути.");
        var low = await AddRecipeAsync("low", "Друго вкусно", step: "Да се вари 10 минути.", status: NutritionStatus.Low);
        var gemini = Gemini();
        var recording = new RecordingDishes(new DishTypeClassifier(gemini, new FakeAiBatchClient(gemini)));

        await DishesAsync(ai: true, classifier: recording, highMediumOnly: highMediumOnly);

        recording.Keys.Count.ShouldBe(sent);
        recording.Keys.ShouldContain(high.ToString("D"));
        (await RecipeAsync(high)).DishTypeSource.ShouldBe(LabelSource.Ai);
        (await RecipeAsync(low)).DishTypeSource.ShouldBe(highMediumOnly ? null : LabelSource.Ai);
        (await NutritionAsync(high)).IsStale.ShouldBeFalse();
        (await NutritionAsync(low)).IsStale.ShouldBeFalse();
    }

    private sealed class RecordingDishes(IDishTypeClassifier inner) : IDishTypeClassifier
    {
        public List<string> Keys { get; } = [];

        public Task<AiBatchResult<DishTypeLabel>> ClassifyAsync(IReadOnlyList<DishTypeInput> recipes, CancellationToken cancellationToken = default)
        {
            Keys.AddRange(recipes.Select(r => r.Key));
            return inner.ClassifyAsync(recipes, cancellationToken);
        }

        public Task<BatchTranslationTicket> SubmitAsync(DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<DishTypeLabel>> PollAsync(string batchId, DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class BudgetedClassifier(IYieldGroupClassifier inner, int callsAllowed) : IYieldGroupClassifier
    {
        public List<int> Sizes { get; } = [];

        public Task<AiBatchResult<YieldGroupLabel>> ClassifyAsync(IReadOnlyList<YieldGroupInput> products, CancellationToken cancellationToken = default)
        {
            if (Sizes.Count >= callsAllowed)
            {
                throw new AiBudgetExceededException("budget");
            }

            Sizes.Add(products.Count);
            return inner.ClassifyAsync(products, cancellationToken);
        }

        public Task<BatchTranslationTicket> SubmitAsync(YieldGroupBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<YieldGroupLabel>> PollAsync(string batchId, YieldGroupBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CountingDishes : IDishTypeClassifier
    {
        public List<string> Keys { get; } = [];

        public Task<AiBatchResult<DishTypeLabel>> ClassifyAsync(IReadOnlyList<DishTypeInput> recipes, CancellationToken cancellationToken = default)
        {
            Keys.AddRange(recipes.Select(r => r.Key));
            return Task.FromResult(new AiBatchResult<DishTypeLabel>(
                [.. recipes.Select(r => new DishTypeLabel(r.Key, DishType.Oven, DishTypeVocabulary.High))], [], AiUsage.Zero));
        }

        public Task<BatchTranslationTicket> SubmitAsync(DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchTranslationPoll<DishTypeLabel>> PollAsync(string batchId, DishTypeBatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    // ---------------------------------------------------------------- export / import

    [Fact]
    public async Task DishTypes_RoundTrip_MarkChangedRecipesStale_ASecondImportChangesNothing_AndAdminIsKept()
    {
        await AddRecipeAsync("ai", "a", DishType.Soup, LabelSource.Ai);
        await AddRecipeAsync("admin", "b", DishType.Cake, LabelSource.Admin);
        await AddRecipeAsync("rule", "c", DishType.Jam, LabelSource.Rule);
        DishTypeFile file;
        await using (var db = database.CreateDbContext())
        {
            file = await DishTypeTransfer.ExportAsync(db, Now, Token);
        }

        file.Recipes.Select(r => (r.ExternalId, r.DishType, r.Source)).ShouldBe([("admin", "Cake", "Admin"), ("ai", "Soup", "Ai")]);
        var bytes = DishTypeTransfer.Serialize(file);
        DishTypeTransfer.Serialize(DishTypeTransfer.Deserialize(bytes)).ShouldBe(bytes);

        await database.ResetAsync();
        var ai = await AddRecipeAsync("ai", "a");
        var admin = await AddRecipeAsync("admin", "b", DishType.Bread, LabelSource.Admin);

        async Task<DishTypeImportSummary> ImportAsync(bool dryRun = false)
        {
            await using var db = database.CreateDbContext();
            return await DishTypeTransfer.ImportAsync(db, file, dryRun, Later, Token);
        }

        (await ImportAsync(dryRun: true)).Applied.ShouldBe(1);
        (await RecipeAsync(ai)).DishType.ShouldBeNull();
        (await NutritionAsync(ai)).IsStale.ShouldBeFalse();

        var first = await ImportAsync();

        (first.Applied, first.Kept).ShouldBe((1, 1));
        (await RecipeAsync(ai)).ShouldSatisfyAllConditions(
            r => r.DishType.ShouldBe(DishType.Soup),
            r => r.DishTypeSource.ShouldBe(LabelSource.Ai));
        (await RecipeAsync(admin)).DishType.ShouldBe(DishType.Bread);
        (await NutritionAsync(ai)).IsStale.ShouldBeTrue();
        (await NutritionAsync(admin)).IsStale.ShouldBeFalse();

        var second = await ImportAsync();

        (second.Applied, second.Unchanged, second.Kept).ShouldBe((0, 1, 1));
    }

    [Fact]
    public async Task MappingFile_CarriesAiAndAdminYieldGroups_ASecondImportChangesNothing_AndAdminIsKept()
    {
        await AddProductAsync("ai", "a", "a", ProductCategory.Pantry, YieldGroup.Rice, LabelSource.Ai);
        await AddProductAsync("admin", "b", "b", ProductCategory.Pantry, YieldGroup.Eggs, LabelSource.Admin);
        await AddProductAsync("rule", "c", "c", ProductCategory.Pantry, YieldGroup.Pasta, LabelSource.Rule);
        NutritionMappingFile file;
        await using (var db = database.CreateDbContext())
        {
            file = (await NutritionMappingTransfer.ExportAsync(db, Now, Token)).Item1;
        }

        file.Products.Select(p => (p.ExternalId, p.YieldGroup, p.YieldGroupSource))
            .ShouldBe([("admin", "Eggs", "Admin"), ("ai", "Rice", "Ai")]);

        await database.ResetAsync();
        var ai = await AddProductAsync("ai", "a", "a", ProductCategory.Pantry);
        var admin = await AddProductAsync("admin", "b", "b", ProductCategory.Pantry, YieldGroup.Fish, LabelSource.Admin);

        async Task<NutritionMappingImportSummary> ImportAsync()
        {
            await using var db = database.CreateDbContext();
            return await NutritionMappingTransfer.ImportAsync(db, file, false, Later, Token);
        }

        var first = await ImportAsync();

        (await ProfileAsync(ai)).ShouldSatisfyAllConditions(
            p => p.YieldGroup.ShouldBe(YieldGroup.Rice),
            p => p.YieldGroupSource.ShouldBe(LabelSource.Ai));
        (await ProfileAsync(admin)).YieldGroup.ShouldBe(YieldGroup.Fish);
        first.Conflicts.ShouldContain(c => c.StartsWith("admin:", StringComparison.Ordinal));

        var second = await ImportAsync();

        second.Applied.ShouldBe(0);
        (await ProfileAsync(ai)).UpdatedAt.ShouldBe(Later);
    }
}
