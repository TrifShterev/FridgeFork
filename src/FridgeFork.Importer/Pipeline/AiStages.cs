using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The AI stages: classify, translate recipes and translate products. Each is resumable.</summary>
internal sealed class AiStages(
    Staging staging,
    ICatalogueClassifier classifier,
    ITranslationService translator,
    TextWriter log)
{
    private const int MaxContextIngredients = TranslationLimits.MaxIngredients;

    // ------------------------------------------------------------------ classify

    public async Task<int> ClassifyAsync(MappedCatalogue catalogue, int poolSize, int? limit, bool resetFailures, CancellationToken ct)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.ClassifyRecipes) + failures.ResetRetryable(StageNames.ClassifyProducts)} retryable failures.");
        }

        var pool = Pool.Build(catalogue, poolSize);
        var scoped = limit is { } max ? pool.Take(max).ToList() : pool.ToList();
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Pool: {pool.Count:N0} Quality dishes; classifying {scoped.Count:N0}."));
        return await ClassifyScopedAsync(scoped, failures, ct);
    }

    /// <summary>
    /// Classifies exactly these recipes (those not classified yet), then the products they use (those not classified yet).
    /// Used by the targeted import, which names its recipes instead of drawing them from the pool.
    /// </summary>
    public async Task<int> ClassifyRecipesAsync(IReadOnlyList<MappedRecipe> recipes, bool resetFailures, CancellationToken ct)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.ClassifyRecipes) + failures.ResetRetryable(StageNames.ClassifyProducts)} retryable failures.");
        }

        return await ClassifyScopedAsync(recipes, failures, ct);
    }

    private async Task<int> ClassifyScopedAsync(IReadOnlyList<MappedRecipe> scoped, FailureStore failures, CancellationToken ct)
    {
        var recipeStore = staging.ClassifiedRecipes;
        var done = recipeStore.LoadAll();
        var todo = scoped
            .Where(r => !done.ContainsKey(r.ExternalId))
            .Select(r => new RecipeClassificationInput(
                r.ExternalId,
                r.TitleBg,
                Description: null, // title and ingredient names only: no method text is sent
                Pool.DistinctProductKeys(r).Take(MaxContextIngredients).ToList(),
                r.StepsBg.Count,
                r.Minutes is >= 1 and <= ClassificationLimits.MaxMinutes ? r.Minutes : null,
                r.SourceCategory))
            .ToList();

        var recipes = await AiStageRunner.RunAsync(
            StageNames.ClassifyRecipes,
            language: null,
            todo,
            i => i.Key,
            batch => AiBatchPlanner.PlanRecipeClassification(batch),
            async (batch, token) =>
            {
                var result = await classifier.ClassifyRecipesAsync(batch, token);
                var valid = result.Items.Where(c => ClassificationCodes.IsValid(c)).ToList();
                recipeStore.Append(valid.Select(c => new ClassifiedRecipe(c.Key, c.Course, c.Cuisine, c.Difficulty)));
                return new BatchOutcome(valid.Select(c => c.Key).ToHashSet(StringComparer.Ordinal), result.Failures, result.Usage);
            },
            failures,
            log,
            ct);
        Print("Recipes", todo.Count, recipes);

        // Products used by the classified pool recipes.
        done = recipeStore.LoadAll();
        var productNames = scoped
            .Where(r => done.ContainsKey(r.ExternalId))
            .SelectMany(Pool.DistinctProductKeys)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var productStore = staging.ClassifiedProducts;
        var productsDone = productStore.LoadAll();
        var productTodo = productNames
            .Select(name => new ProductClassificationInput(ProductKeys.For(name), name))
            .Where(p => !productsDone.ContainsKey(p.Key))
            .ToList();
        var nameByKey = productNames.ToDictionary(ProductKeys.For, n => n, StringComparer.Ordinal);

        var products = await AiStageRunner.RunAsync(
            StageNames.ClassifyProducts,
            language: null,
            productTodo,
            p => p.Key,
            batch => AiBatchPlanner.PlanProductClassification(batch),
            async (batch, token) =>
            {
                var result = await classifier.ClassifyProductsAsync(batch, token);
                var valid = result.Items.Where(c => ClassificationCodes.IsValid(c)).ToList();
                productStore.Append(valid.Select(c => new ClassifiedProduct(c.Key, nameByKey[c.Key], c.Category, c.IsPantryStaple)));
                return new BatchOutcome(valid.Select(c => c.Key).ToHashSet(StringComparer.Ordinal), result.Failures, result.Usage);
            },
            failures,
            log,
            ct);
        Print("Products", productTodo.Count, products);
        return recipes.Stopped || products.Stopped ? 1 : 0;
    }

    // ------------------------------------------------------------------ translate

    public async Task<int> TranslateAsync(MappedCatalogue catalogue, SelectionFile selection, int? limit, bool resetFailures, CancellationToken ct)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.TranslateRecipes) + failures.ResetRetryable(StageNames.TranslateProducts)} retryable failures.");
        }

        var recipes = SelectedRecipes(catalogue, selection)
            .Take(limit ?? int.MaxValue)
            .ToList();
        var hashByKey = recipes.ToDictionary(r => r.ExternalId, r => r.SourceHash, StringComparer.Ordinal);
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Translating {recipes.Count:N0} selected recipes (original BG text from the source) to EN and FI."));

        var stopped = false;
        var store = staging.RecipeTranslations;
        foreach (var language in new[] { TranslationLanguage.En, TranslationLanguage.Fi })
        {
            var iso = language.ToIsoCode();
            var existing = store.LoadAll();
            var sources = recipes
                .Where(r => !(existing.TryGetValue(r.ExternalId + "|" + iso, out var d) && d.SourceHash == r.SourceHash))
                .Select(r => new RecipeTranslationSource(r.ExternalId, TranslationText(r)))
                .ToList();

            var result = await AiStageRunner.RunAsync(
                StageNames.TranslateRecipes,
                iso,
                sources,
                s => s.Key,
                batch => AiBatchPlanner.PlanRecipeTranslation(batch),
                async (batch, token) =>
                {
                    var translated = await translator.TranslateRecipesAsync(new RecipeTranslationBatchRequest(batch, [language], TranslationLanguage.Bg), token);
                    var items = translated.Items.Where(t => t.Language == language).ToList();
                    store.Append(items.Select(t => new TranslatedRecipeRecord(t.Key, iso, t.Text.Title, t.Text.Description, [.. t.Text.IngredientNames], [.. t.Text.Steps], hashByKey[t.Key])));
                    return new BatchOutcome(items.Select(t => t.Key).ToHashSet(StringComparer.Ordinal), translated.Failures, translated.Usage);
                },
                failures,
                log,
                ct);
            Print("Recipes " + iso, sources.Count, result);
            stopped |= result.Stopped;
            if (result.Stopped)
            {
                break;
            }
        }

        // Product names for the products the translated selection uses.
        var productNames = recipes.SelectMany(Pool.DistinctProductKeys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var synonyms = catalogue.Products.ToDictionary(p => p.Key, p => p.SynonymsBg, StringComparer.Ordinal);
        var productStore = staging.ProductTranslations;
        foreach (var language in new[] { TranslationLanguage.En, TranslationLanguage.Fi })
        {
            if (stopped)
            {
                break;
            }

            var iso = language.ToIsoCode();
            var existing = productStore.LoadAll();
            var nameByKey = productNames.ToDictionary(ProductKeys.For, n => n, StringComparer.Ordinal);
            var sources = productNames
                .Where(n => !existing.ContainsKey(ProductKeys.For(n) + "|" + iso))
                .Select(n => new ProductTranslationSource(ProductKeys.For(n), n, synonyms.GetValueOrDefault(n) ?? []))
                .ToList();

            var result = await AiStageRunner.RunAsync(
                StageNames.TranslateProducts,
                iso,
                sources,
                s => s.Key,
                batch => AiBatchPlanner.PlanProductTranslation(batch),
                async (batch, token) =>
                {
                    var translated = await translator.TranslateProductsAsync(new ProductTranslationBatchRequest(batch, [language], TranslationLanguage.Bg), token);
                    var items = translated.Items.Where(t => t.Language == language).ToList();
                    productStore.Append(items.Select(t => new TranslatedProductRecord(t.Key, iso, t.Name, [.. t.Synonyms])));
                    return new BatchOutcome(items.Select(t => t.Key).ToHashSet(StringComparer.Ordinal), translated.Failures, translated.Usage);
                },
                failures,
                log,
                ct);
            Print("Products " + iso, sources.Count, result);
            stopped |= result.Stopped;
        }

        return stopped ? 1 : 0;
    }

    // ------------------------------------------------------------------ shared

    /// <summary>The ingredient notes sent for translation: non-empty notes in ingredient order, each cut to the AI input limit.</summary>
    public static List<string> NotesOf(MappedRecipe recipe) =>
        recipe.Ingredients
            .Select(i => i.NoteBg?.Trim())
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!.Length <= TranslationLimits.MaxIngredientNameLength ? n : n[..TranslationLimits.MaxIngredientNameLength])
            .ToList();

    /// <summary>The original BG text of the recipe as read from the source (the BG Source translation).</summary>
    internal static RecipeText TranslationText(MappedRecipe recipe) =>
        new(recipe.TitleBg, null, NotesOf(recipe), recipe.StepsBg);

    public static List<MappedRecipe> SelectedRecipes(MappedCatalogue catalogue, SelectionFile selection)
    {
        var keys = selection.Keys.ToHashSet(StringComparer.Ordinal);
        return catalogue.Recipes.Where(r => keys.Contains(r.ExternalId)).OrderBy(r => r.SourceId).ToList();
    }

    private void Print(string what, int requested, StageResult result)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{what}: {requested:N0} to do, {result.Succeeded:N0} done this run, {result.Rejected:N0} rejected (permanent), {result.Exhausted:N0} gave up after {AiStageRunner.MaxAttempts} attempts{(result.Stopped ? ", STOPPED: " + result.StopReason : string.Empty)}. Calls {result.Usage.Calls:N0}, tokens in {result.Usage.InputTokens:N0} / out {result.Usage.OutputTokens:N0}.");
        log.WriteLine(text);
    }
}
