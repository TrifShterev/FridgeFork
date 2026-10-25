using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The four AI stages: classify, rewrite, translate recipes and translate products. Each is resumable.</summary>
internal sealed class AiStages(
    Staging staging,
    ICatalogueClassifier classifier,
    IRecipeRewriter rewriter,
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

    // ------------------------------------------------------------------ rewrite

    public async Task<int> RewriteAsync(MappedCatalogue catalogue, SelectionFile selection, int? limit, bool resetFailures, CancellationToken ct)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.Rewrite)} retryable failures.");
        }

        var store = staging.Rewrites;
        var done = store.LoadAll();
        var selected = SelectedRecipes(catalogue, selection);
        var todo = selected
            .Where(r => !(done.TryGetValue(r.ExternalId, out var d) && d.SourceHash == r.SourceHash))
            .Take(limit ?? int.MaxValue)
            .ToList();
        var byKey = todo.ToDictionary(r => r.ExternalId, StringComparer.Ordinal);
        var sources = todo
            .Select(r => new RecipeRewriteSource(
                r.ExternalId,
                r.TitleBg,
                Description: null,
                Pool.DistinctProductKeys(r).Take(MaxContextIngredients).ToList(),
                r.StepsBg))
            .ToList();
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Rewriting {sources.Count:N0} of {selected.Count:N0} selected recipes."));

        var result = await AiStageRunner.RunAsync(
            StageNames.Rewrite,
            language: null,
            sources,
            s => s.Key,
            batch => AiBatchPlanner.PlanRecipeRewrite(batch),
            async (batch, token) =>
            {
                var rewritten = await rewriter.RewriteRecipesAsync(batch, token);
                store.Append(rewritten.Items.Select(i => new RewrittenRecord(i.Key, byKey[i.Key].SourceHash, i.Title, i.Description, [.. i.Steps])));
                return Results.Outcome(rewritten, i => i.Key);
            },
            failures,
            log,
            ct);
        Print("Rewrite", sources.Count, result);
        return result.Stopped ? 1 : 0;
    }

    // ------------------------------------------------------------------ translate

    public async Task<int> TranslateAsync(MappedCatalogue catalogue, SelectionFile selection, int? limit, bool resetFailures, CancellationToken ct)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.TranslateRecipes) + failures.ResetRetryable(StageNames.TranslateProducts)} retryable failures.");
        }

        var rewrites = staging.Rewrites.LoadAll();
        var recipes = SelectedRecipes(catalogue, selection)
            .Where(r => rewrites.TryGetValue(r.ExternalId, out var w) && w.SourceHash == r.SourceHash)
            .Take(limit ?? int.MaxValue)
            .ToList();
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Translating {recipes.Count:N0} rewritten recipes (BG source = rewritten text) to EN and FI."));

        var stopped = false;
        var store = staging.RecipeTranslations;
        foreach (var language in new[] { TranslationLanguage.En, TranslationLanguage.Fi })
        {
            var iso = language.ToIsoCode();
            var existing = store.LoadAll();
            var sources = recipes
                .Where(r => !existing.ContainsKey(r.ExternalId + "|" + iso))
                .Select(r => new RecipeTranslationSource(r.ExternalId, TranslationText(r, rewrites[r.ExternalId])))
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
                    store.Append(items.Select(t => new TranslatedRecipeRecord(t.Key, iso, t.Text.Title, t.Text.Description, [.. t.Text.IngredientNames], [.. t.Text.Steps])));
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

    private static RecipeText TranslationText(MappedRecipe recipe, RewrittenRecord rewrite) =>
        new(rewrite.Title, rewrite.Description, NotesOf(recipe), rewrite.Steps);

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
