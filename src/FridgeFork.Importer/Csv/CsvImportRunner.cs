using System.Diagnostics;
using System.Globalization;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Csv;

internal sealed record CsvImportOptions(
    string CsvPath,
    string ImagesDirectory,
    int Count,
    int? Limit,
    string? Target,
    bool DryRun,
    bool ResetFailures,
    bool SkipPhotos,
    int MaxParallel = 8,
    int StructureBatch = 5,
    int TranslateBatch = 10);

/// <summary>
/// The <c>import-csv</c> verb: the English CSV (Kaggle "Food Ingredients and Recipe Dataset with Images", CC BY-SA 3.0) into the catalogue. English is the Source language; BG and FI
/// are AI drafts. Stages (each resumable, state in <c>.local/importer/csv/</c>): read, structure (course, cuisine, difficulty,
/// minutes, servings and one canonical ingredient row per line), products (match existing by EN name/synonym; new ones are
/// classified and translated), translate (recipes to BG and FI), load (idempotent by ExternalId "epi:N"), photos.
/// </summary>
internal sealed class CsvImportRunner(ImporterSettings settings)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly TranslationLanguage[] Targets = [TranslationLanguage.Bg, TranslationLanguage.Fi];

    private readonly Staging _staging = new(Path.Combine(settings.StagingDirectory, "csv"));

    public async Task<int> RunAsync(CsvImportOptions options, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        if (!File.Exists(options.CsvPath))
        {
            await Console.Error.WriteLineAsync($"CSV not found: {options.CsvPath}");
            return 2;
        }

        if (!Directory.Exists(options.ImagesDirectory))
        {
            await Console.Error.WriteLineAsync($"Images folder not found: {options.ImagesDirectory}");
            return 2;
        }

        // ---------------------------------------------------------------- 1 read
        var read = CsvRecipeReader.Read(options.CsvPath, options.ImagesDirectory, options.Count);
        var rows = options.Limit is { } limit ? read.Rows.Take(limit).ToList() : read.Rows.ToList();
        Console.WriteLine(string.Create(Inv, $"CSV: {read.RowsRead:N0} rows read, {read.SkippedNoImage:N0} skipped (no photo), {read.Skipped.Values.Sum():N0} skipped (unusable); {rows.Count:N0} usable{(options.Limit is null ? string.Empty : $" (limited to {options.Limit:N0})")}."));
        foreach (var (reason, n) in read.Skipped)
        {
            Console.WriteLine(string.Create(Inv, $"  skipped, {reason}: {n:N0}"));
        }

        await using var db = OpenTarget(options.Target);
        if (await db.Database.GetPendingMigrationsAsync(ct) is { } pending && pending.Any())
        {
            await Console.Error.WriteLineAsync($"The target database has pending migrations ({string.Join(", ", pending)}). Run 'dotnet ef database update' first.");
            return 2;
        }

        var failures = _staging.Failures();
        if (options.ResetFailures)
        {
            var reset = new[] { StageNames.StructureRecipes, StageNames.ClassifyProducts, StageNames.TranslateProducts, StageNames.TranslateRecipes }.Sum(failures.ResetRetryable);
            failures.Save();
            Console.WriteLine($"Reset {reset} retryable failures.");
        }

        var summary = new CsvSummary { RowsRead = read.RowsRead, SkippedNoImage = read.SkippedNoImage, SkippedUnusable = read.Skipped.Values.Sum(), Usable = rows.Count };
        var stopped = false;

        await using var provider = options.DryRun ? null : BuildServices();
        if (!options.DryRun)
        {
            // ------------------------------------------------------------ 2 structure
            var structurer = provider!.GetRequiredService<IRecipeStructurer>();
            stopped = await StructureAsync(rows, structurer, failures, summary, options, ct);
        }

        var structured = _staging.StructuredRecipes.LoadAll();
        var inScope = rows.Where(r => structured.TryGetValue(r.Key, out var s) && s.InputHash == r.InputHash).ToList();
        summary.Structured = inScope.Count;

        // ---------------------------------------------------------------- 3 products
        var matcher = await ProductMatcher.LoadAsync(db, ct);
        var names = CsvLoadPlanner.DistinctProductNames(inScope.Select(r => structured[r.Key]));
        var unmatched = names.Where(n => matcher.Match(n) is null).ToList();
        summary.ProductsMatched = names.Count - unmatched.Count;
        Console.WriteLine(string.Create(Inv, $"Products: {names.Count:N0} distinct in {inScope.Count:N0} structured recipes; {summary.ProductsMatched:N0} match existing products ({matcher.ProductCount:N0} known), {unmatched.Count:N0} new."));

        if (!stopped && !options.DryRun)
        {
            stopped = await ProductsAsync(unmatched, provider!.GetRequiredService<ICatalogueClassifier>(), provider!.GetRequiredService<ITranslationService>(), failures, summary, options, ct);
        }

        // ---------------------------------------------------------------- 4 translate
        if (!stopped && !options.DryRun)
        {
            stopped = await TranslateRecipesAsync(inScope, structured, provider!.GetRequiredService<ITranslationService>(), failures, summary, options, ct);
        }

        // ---------------------------------------------------------------- 5 load
        var plan = CsvLoadPlanner.Build(
            rows,
            structured,
            _staging.RecipeTranslations.LoadAll(),
            _staging.ClassifiedProducts.LoadAll(),
            _staging.ProductTranslations.LoadAll(),
            matcher);
        summary.Loadable = plan.Recipes.Count;
        summary.NotLoaded = plan.NotLoaded;
        Console.WriteLine(string.Create(Inv, $"Loadable: {plan.Recipes.Count:N0} of {rows.Count:N0} recipes ({plan.ProductsMatched:N0} matched products, {plan.ProductsNew:N0} new products to create)."));
        foreach (var (reason, n) in plan.NotLoaded)
        {
            Console.WriteLine(string.Create(Inv, $"  not loadable, {reason}: {n:N0}"));
        }

        if (options.DryRun)
        {
            Console.WriteLine(string.Create(Inv, $"Dry run: would upsert {plan.NewProducts.Count:N0} new products and {plan.Recipes.Count:N0} recipes ({plan.Recipes.Sum(r => r.Mapped.Ingredients.Count):N0} ingredient lines, {plan.Recipes.Sum(r => r.En.Steps.Count):N0} steps x 3 languages) and {(options.SkipPhotos ? 0 : plan.Recipes.Count):N0} photos. No AI calls, nothing written."));
            return 0;
        }

        if (plan.Recipes.Count > 0)
        {
            db.ChangeTracker.Clear();
            var result = await new CatalogueLoader(db, Console.Out, Language.En).LoadAsync(plan.NewProducts, plan.Recipes, ct, plan.KnownProductIds);
            summary.Load = result;
        }

        // ---------------------------------------------------------------- 6 photos
        if (!options.SkipPhotos)
        {
            db.ChangeTracker.Clear();
            var byId = rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
            var photos = await CsvPhotoStage.RunAsync(db, byId, provider!.GetRequiredService<IImageProcessor>(), provider!.GetRequiredService<IImageStore>(), Console.Out, ct);
            summary.Photos = photos;
        }

        summary.Failed = failures.All.Where(f => f.Stage is StageNames.StructureRecipes or StageNames.ClassifyProducts or StageNames.TranslateProducts or StageNames.TranslateRecipes).ToList();
        summary.Stopped = stopped;
        Print(summary, stopwatch.Elapsed);

        return stopped || plan.Recipes.Count < rows.Count ? 1 : 0;
    }

    // ------------------------------------------------------------------ stages

    private async Task<bool> StructureAsync(
        IReadOnlyList<CsvRecipeRow> rows,
        IRecipeStructurer structurer,
        FailureStore failures,
        CsvSummary summary,
        CsvImportOptions options,
        CancellationToken ct)
    {
        var store = _staging.StructuredRecipes;
        var done = store.LoadAll();
        var todo = rows
            .Where(r => !(done.TryGetValue(r.Key, out var d) && d.InputHash == r.InputHash))
            .ToList();
        var hashByKey = rows.ToDictionary(r => r.Key, r => r.InputHash, StringComparer.Ordinal);
        Console.WriteLine(string.Create(Inv, $"Structure: {todo.Count:N0} recipes to do, {rows.Count - todo.Count:N0} already staged."));

        var result = await AiStageRunner.RunAsync(
            StageNames.StructureRecipes,
            language: null,
            todo,
            r => r.Key,
            batch => AiBatchPlanner.Plan(batch, options.StructureBatch),
            async (batch, token) =>
            {
                var inputs = batch.Select(r => new RecipeStructureInput(r.Key, r.Title, r.IngredientLines, r.Steps)).ToList();
                var answer = await structurer.StructureRecipesAsync(inputs, token);
                var valid = answer.Items.Where(IsValid).ToList();
                store.Append(valid.Select(s => new StructuredRecipeRecord(
                    s.Key,
                    s.Course,
                    s.Cuisine,
                    s.Difficulty,
                    s.TotalMinutes,
                    s.BaseServings,
                    s.Ingredients.Select(i => new StructuredRowRecord(i.Product, i.Amount, i.AmountMax, i.Unit.ToString(), i.Optional, i.Note, i.Skip)).ToList(),
                    hashByKey[s.Key])));
                return new BatchOutcome(valid.Select(s => s.Key).ToHashSet(StringComparer.Ordinal), answer.Failures, answer.Usage);
            },
            failures,
            Console.Out,
            ct,
            options.MaxParallel);
        summary.StructureStage = result;
        PrintStage("Structure", todo.Count, result);
        return result.Stopped;
    }

    private static bool IsValid(StructuredRecipe s) =>
        Enum.TryParse<Course>(s.Course, false, out _)
        && Enum.TryParse<Difficulty>(s.Difficulty, false, out _)
        && ClassificationVocabulary.Cuisine.All.Contains(s.Cuisine, StringComparer.Ordinal)
        && s.TotalMinutes > 0
        && s.BaseServings > 0;

    private async Task<bool> ProductsAsync(
        IReadOnlyList<string> unmatched,
        ICatalogueClassifier classifier,
        ITranslationService translator,
        FailureStore failures,
        CsvSummary summary,
        CsvImportOptions options,
        CancellationToken ct)
    {
        // Classification (category, pantry staple).
        var classStore = _staging.ClassifiedProducts;
        var classified = classStore.LoadAll();
        var classTodo = unmatched
            .Select(n => new ProductClassificationInput(ProductKeys.For(n), n))
            .Where(p => !classified.ContainsKey(p.Key))
            .ToList();
        var nameByKey = unmatched.ToDictionary(ProductKeys.For, n => n, StringComparer.Ordinal);

        var classResult = await AiStageRunner.RunAsync(
            StageNames.ClassifyProducts,
            language: null,
            classTodo,
            p => p.Key,
            batch => AiBatchPlanner.PlanProductClassification(batch),
            async (batch, token) =>
            {
                var answer = await classifier.ClassifyProductsAsync(batch, token);
                var valid = answer.Items.Where(c => ClassificationCodes.IsValid(c)).ToList();
                classStore.Append(valid.Select(c => new ClassifiedProduct(c.Key, nameByKey[c.Key], c.Category, c.IsPantryStaple)));
                return new BatchOutcome(valid.Select(c => c.Key).ToHashSet(StringComparer.Ordinal), answer.Failures, answer.Usage);
            },
            failures,
            Console.Out,
            ct,
            options.MaxParallel);
        summary.ClassifyStage = classResult;
        PrintStage("Products classify", classTodo.Count, classResult);
        if (classResult.Stopped)
        {
            return true;
        }

        // Translation (EN source to BG and FI drafts).
        var store = _staging.ProductTranslations;
        foreach (var language in Targets)
        {
            var iso = language.ToIsoCode();
            var existing = store.LoadAll();
            var sources = unmatched
                .Where(n => !existing.ContainsKey(ProductKeys.For(n) + "|" + iso))
                .Select(n => new ProductTranslationSource(ProductKeys.For(n), n, []))
                .ToList();

            var result = await AiStageRunner.RunAsync(
                StageNames.TranslateProducts,
                iso,
                sources,
                s => s.Key,
                batch => AiBatchPlanner.PlanProductTranslation(batch),
                async (batch, token) =>
                {
                    var answer = await translator.TranslateProductsAsync(new ProductTranslationBatchRequest(batch, [language], TranslationLanguage.En), token);
                    var items = answer.Items.Where(t => t.Language == language).ToList();
                    store.Append(items.Select(t => new TranslatedProductRecord(t.Key, iso, t.Name, [.. t.Synonyms])));
                    return new BatchOutcome(items.Select(t => t.Key).ToHashSet(StringComparer.Ordinal), answer.Failures, answer.Usage);
                },
                failures,
                Console.Out,
                ct,
                options.MaxParallel);
            summary.ProductTranslateStages.Add(result);
            PrintStage("Products " + iso, sources.Count, result);
            if (result.Stopped)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> TranslateRecipesAsync(
        IReadOnlyList<CsvRecipeRow> rows,
        IReadOnlyDictionary<string, StructuredRecipeRecord> structured,
        ITranslationService translator,
        FailureStore failures,
        CsvSummary summary,
        CsvImportOptions options,
        CancellationToken ct)
    {
        var store = _staging.RecipeTranslations;
        var texts = rows.ToDictionary(r => r.Key, r => CsvRecipeText.Build(r, structured[r.Key]), StringComparer.Ordinal);
        var hashes = texts.ToDictionary(p => p.Key, p => CsvRecipeText.Hash(p.Value), StringComparer.Ordinal);

        foreach (var language in Targets)
        {
            var iso = language.ToIsoCode();
            var existing = store.LoadAll();
            var sources = rows
                .Where(r => !(existing.TryGetValue(r.Key + "|" + iso, out var d) && d.SourceHash == hashes[r.Key]))
                .Select(r => new RecipeTranslationSource(r.Key, texts[r.Key]))
                .ToList();

            var result = await AiStageRunner.RunAsync(
                StageNames.TranslateRecipes,
                iso,
                sources,
                s => s.Key,
                batch => AiBatchPlanner.PlanRecipeTranslation(batch, options.TranslateBatch),
                async (batch, token) =>
                {
                    var answer = await translator.TranslateRecipesAsync(new RecipeTranslationBatchRequest(batch, [language], TranslationLanguage.En), token);
                    var items = answer.Items.Where(t => t.Language == language).ToList();
                    store.Append(items.Select(t => new TranslatedRecipeRecord(t.Key, iso, t.Text.Title, t.Text.Description, [.. t.Text.IngredientNames], [.. t.Text.Steps], hashes[t.Key])));
                    return new BatchOutcome(items.Select(t => t.Key).ToHashSet(StringComparer.Ordinal), answer.Failures, answer.Usage);
                },
                failures,
                Console.Out,
                ct,
                options.MaxParallel);
            summary.RecipeTranslateStages.Add(result);
            PrintStage("Recipes " + iso, sources.Count, result);
            if (result.Stopped)
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ wiring

    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddAi(settings.Configuration);
        services.AddStorage(settings.Configuration, new ImporterHostEnvironment(ImporterSettings.RepositoryRoot()));
        var provider = services.BuildServiceProvider();

        var ai = provider.GetRequiredService<IOptions<AiOptions>>().Value;
        Console.WriteLine(ai.Provider == AiProvider.Fake
            ? "AI provider: Fake (no real calls)."
            : ai.Provider == AiProvider.OpenRouter
            ? $"AI provider: OpenRouter, bulk model {ai.OpenRouter.EffectiveBulkModel}, instant model {ai.OpenRouter.InstantModel}, classification model {ai.OpenRouter.ClassificationModel}, fallback model {ai.OpenRouter.FallbackModel ?? "none"}. REAL CALLS: cap {ai.OpenRouter.MaxRequestsPerDay:N0} billable requests per run, {ai.OpenRouter.RequestsPerMinute} per minute."
            : $"AI provider: {ai.Provider}, model {ai.Model}. REAL CALLS: the daily cap is {ai.Gemini.MaxRequestsPerDay:N0} requests per run, {ai.Gemini.RequestsPerMinute} per minute.");

        var storage = provider.GetRequiredService<IOptions<StorageOptions>>().Value;
        Console.WriteLine(storage.Provider == StorageProvider.R2
            ? $"Photo storage: R2 bucket {storage.R2.Bucket}."
            : $"Photo storage: file system at {StorageServiceCollectionExtensions.ResolveRoot(storage.RootDirectory, ImporterSettings.RepositoryRoot())} (the folder the API serves /api/v1/media from).");
        Console.WriteLine($"Staging folder: {_staging.Root}");
        return provider;
    }

    private FridgeForkDbContext OpenTarget(string? target)
    {
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(target ?? settings.TargetConnectionString);
        var db = new FridgeForkDbContext(builder.Options);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        return db;
    }

    // ------------------------------------------------------------------ output

    private static void PrintStage(string what, int requested, StageResult result) =>
        Console.WriteLine(string.Create(
            Inv,
            $"{what}: {requested:N0} to do, {result.Succeeded:N0} done this run, {result.Rejected:N0} rejected (permanent), {result.Exhausted:N0} gave up after {AiStageRunner.MaxAttempts} attempts{(result.Stopped ? ", STOPPED: " + result.StopReason : string.Empty)}. Calls {result.Usage.Calls:N0}, tokens in {result.Usage.InputTokens:N0} / out {result.Usage.OutputTokens:N0}."));

    private static void Print(CsvSummary s, TimeSpan elapsed)
    {
        Console.WriteLine();
        Console.WriteLine("=== import-csv summary ===");
        Console.WriteLine(string.Create(Inv, $"Rows read {s.RowsRead:N0}; skipped (no photo) {s.SkippedNoImage:N0}; skipped (unusable) {s.SkippedUnusable:N0}; usable {s.Usable:N0}."));
        Console.WriteLine(string.Create(Inv, $"Structured {s.Structured:N0}; failed (structure) {FailedCount(s, StageNames.StructureRecipes):N0}."));
        Console.WriteLine(string.Create(Inv, $"Products: matched {s.ProductsMatched:N0} existing, new {s.Load?.ProductsInserted ?? 0:N0} created; failed (classify) {FailedCount(s, StageNames.ClassifyProducts):N0}, failed (translate) {FailedCount(s, StageNames.TranslateProducts):N0}."));
        Console.WriteLine(string.Create(Inv, $"Recipe translation failed {FailedCount(s, StageNames.TranslateRecipes):N0} (units, BG + FI)."));
        Console.WriteLine(string.Create(Inv, $"Loadable {s.Loadable:N0}; recipes inserted {s.Load?.RecipesInserted ?? 0:N0}, updated {s.Load?.RecipesUpdated ?? 0:N0}, frozen {s.Load?.RecipesFrozen ?? 0:N0}, unchanged {s.Load?.RecipesUnchanged ?? 0:N0}."));
        if (s.Photos is { } p)
        {
            Console.WriteLine(string.Create(Inv, $"Photos: {p.Pending:N0} pending, {p.Stored:N0} stored, {p.Failed:N0} failed, {p.MissingFile:N0} file missing."));
        }

        var usage = (s.StructureStage?.Usage ?? AiUsage.Zero) + (s.ClassifyStage?.Usage ?? AiUsage.Zero)
            + s.ProductTranslateStages.Aggregate(AiUsage.Zero, (a, r) => a + r.Usage)
            + s.RecipeTranslateStages.Aggregate(AiUsage.Zero, (a, r) => a + r.Usage);
        Console.WriteLine(string.Create(Inv, $"AI this run: {usage.Calls:N0} calls, tokens in {usage.InputTokens:N0} / out {usage.OutputTokens:N0}."));
        if (s.Stopped)
        {
            Console.WriteLine("STOPPED early by a provider error or the request budget; run the same command again to resume.");
        }

        Console.WriteLine($"Done in {elapsed:mm\\:ss}.");
    }

    private static int FailedCount(CsvSummary s, string stage) => s.Failed.Count(f => f.Stage == stage);

    /// <summary>Status lines for the csv pipeline (counts only), or empty when it never ran.</summary>
    public static IEnumerable<string> StatusLines(string stagingDirectory)
    {
        var staging = new Staging(Path.Combine(stagingDirectory, "csv"));
        if (!Directory.Exists(staging.Root))
        {
            yield break;
        }

        var translations = staging.RecipeTranslations.LoadAll().Keys;
        var productTranslations = staging.ProductTranslations.LoadAll().Keys;
        yield return "## English CSV import (csv/)";
        yield return string.Empty;
        yield return $"- Structured recipes: {staging.StructuredRecipes.LoadAll().Count:N0}";
        yield return $"- Recipe drafts: BG {translations.Count(k => k.EndsWith("|bg", StringComparison.Ordinal)):N0}, FI {translations.Count(k => k.EndsWith("|fi", StringComparison.Ordinal)):N0}";
        yield return $"- New products classified: {staging.ClassifiedProducts.LoadAll().Count:N0}; drafts BG {productTranslations.Count(k => k.EndsWith("|bg", StringComparison.Ordinal)):N0}, FI {productTranslations.Count(k => k.EndsWith("|fi", StringComparison.Ordinal)):N0}";
        foreach (var group in staging.Failures().All.GroupBy(f => (f.Stage, f.Reason, f.Permanent)).OrderBy(g => g.Key.Stage, StringComparer.Ordinal))
        {
            yield return string.Create(Inv, $"- failures, {group.Key.Stage}: {group.Key.Reason}{(group.Key.Permanent ? " (permanent)" : string.Empty)}: {group.Count():N0}");
        }

        yield return string.Empty;
    }

    private sealed class CsvSummary
    {
        public int RowsRead { get; init; }
        public int SkippedNoImage { get; init; }
        public int SkippedUnusable { get; init; }
        public int Usable { get; init; }
        public int Structured { get; set; }
        public int ProductsMatched { get; set; }
        public int Loadable { get; set; }
        public SortedDictionary<string, int> NotLoaded { get; set; } = [];
        public LoadResult? Load { get; set; }
        public PhotoStageResult? Photos { get; set; }
        public StageResult? StructureStage { get; set; }
        public StageResult? ClassifyStage { get; set; }
        public List<StageResult> ProductTranslateStages { get; } = [];
        public List<StageResult> RecipeTranslateStages { get; } = [];
        public List<FailureRecord> Failed { get; set; } = [];
        public bool Stopped { get; set; }
    }

    /// <summary>The host environment <c>AddStorage()</c> needs: the content root is the repository root, as for the API.</summary>
    private sealed class ImporterHostEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "FridgeFork.Importer";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
