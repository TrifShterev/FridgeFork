using System.Diagnostics;
using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The verbs of the import run: classify, select, translate, load, status.</summary>
internal sealed class PipelineRunner(ImporterSettings settings)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly Staging _staging = new(settings.StagingDirectory);

    // ------------------------------------------------------------------ AI wiring

    private ServiceProvider BuildAi()
    {
        var services = new ServiceCollection();
        services.AddImporterConsoleLogging();
        services.AddPersistence(settings.PersistenceConfiguration);
        services.AddAi(settings.Configuration);
        var provider = services.BuildServiceProvider();
        var ai = provider.GetRequiredService<IOptions<AiOptions>>().Value;
        Console.WriteLine(ai.Provider == AiProvider.Fake
            ? "AI provider: Fake (no real calls)."
            : ai.Provider == AiProvider.OpenRouter
            ? ImporterLogging.OpenRouterBanner(ai)
            :$"AI provider: {ai.Provider}, model {ai.Model}. REAL CALLS: the daily cap is {ai.Gemini.MaxRequestsPerDay:N0} requests per run, {ai.Gemini.RequestsPerMinute} per minute.");
        Console.WriteLine($"Staging folder: {_staging.Root}");
        return provider;
    }

    private AiStages Stages(ServiceProvider provider) => new(
        _staging,
        provider.GetRequiredService<ICatalogueClassifier>(),
        provider.GetRequiredService<ITranslationService>(),
        Console.Out);

    private Task<MappedCatalogue> ReadAsync(CancellationToken ct) => CatalogueSource.ReadAndMapAsync(settings.SourceConnectionString, ct);

    private SelectionFile? RequireSelection()
    {
        var selection = _staging.LoadSelection();
        if (selection is null)
        {
            Console.Error.WriteLine("No selection yet. Run 'select' first.");
        }

        return selection;
    }

    // ------------------------------------------------------------------ verbs

    public async Task<int> ClassifyAsync(int poolSize, int? limit, bool resetFailures, CancellationToken ct)
    {
        await using var provider = BuildAi();
        var catalogue = await ReadAsync(ct);
        PrintUnmapped(catalogue);
        return await Stages(provider).ClassifyAsync(catalogue, poolSize, limit, resetFailures, ct);
    }

    public async Task<int> ClassifyDietsAsync(string? target, bool all, int? limit, bool resetFailures, string? only, CancellationToken ct)
    {
        if (only is not null && !only.Equals("products", StringComparison.OrdinalIgnoreCase) && !only.Equals("recipes", StringComparison.OrdinalIgnoreCase))
        {
            await Console.Error.WriteLineAsync("--only must be 'products' or 'recipes'.");
            return 2;
        }

        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var stages = new DietStages(_staging, provider.GetRequiredService<ICatalogueClassifier>(), Console.Out);
        var summary = await stages.RunAsync(
            db, all, limit, resetFailures, ct,
            doProducts: !string.Equals(only, "recipes", StringComparison.OrdinalIgnoreCase),
            doRecipes: !string.Equals(only, "products", StringComparison.OrdinalIgnoreCase));
        DietStages.Print(summary, Console.Out);
        return summary.Stopped ? 1 : 0;
    }

    public async Task<int> DraftShopHintsAsync(string? target, IReadOnlyList<string> langs, int top, bool onlyMissing, CancellationToken ct)
    {
        var targets = new List<TranslationLanguage>();
        foreach (var code in langs.SelectMany(l => l.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            TranslationLanguage parsed;
            try
            {
                parsed = TranslationLanguages.ParseIsoCode(code);
            }
            catch (Exception)
            {
                await Console.Error.WriteLineAsync($"Unknown language '{code}' (use bg, en, fi).");
                return 2;
            }

            if (!targets.Contains(parsed))
            {
                targets.Add(parsed);
            }
        }

        if (targets.Count is < 1 or > 3 || top < 1)
        {
            await Console.Error.WriteLineAsync("Give 1-3 languages and --top >= 1.");
            return 2;
        }

        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var stage = new ShopHintStage(_staging, provider.GetRequiredService<Application.Translation.ShopHints.IShopHintDrafter>(), Console.Out);
        var summary = await stage.RunAsync(db, targets, top, onlyMissing, ct);
        ShopHintStage.Print(summary, Console.Out);
        return 0;
    }

    public async Task<int> ExportShopHintsAsync(string? target, string? outPath, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var (file, skipped) = await ShopHintTransferRunner.ExportAsync(db, DateTime.UtcNow, ct);
        var path = Path.GetFullPath(outPath ?? ShopHintTransferRunner.DefaultPath());
        await ShopHintTransferRunner.WriteFileAsync(path, file, ct);
        var c = file.Header.Counts;
        Console.WriteLine($"Exported {c.Products:N0} products ({c.Names:N0} names, {c.Terms:N0} reviewed terms, {c.Packs:N0} reviewed packs) to {path}. Skipped {skipped:N0} products with no ExternalId.");
        return 0;
    }

    public async Task<int> ImportShopHintsAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? ShopHintTransferRunner.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"File not found: {path}");
            return 2;
        }

        ShopHintFile file;
        try
        {
            file = await ShopHintTransferRunner.ReadFileAsync(path, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await ShopHintTransferRunner.ImportAsync(db, file, dryRun, DateTime.UtcNow, ct);
        summary.Print(Console.Out, dryRun);
        if (!dryRun && (summary.NamesChanged + summary.TermsSet + summary.PacksSet) > 0)
        {
            Console.WriteLine("A running API keeps the catalogue in memory: call POST /api/v1/admin/catalogue/reload (Admin) so it picks up the new names.");
        }

        return 0;
    }

    public async Task<int> DraftAllergensAsync(string? target, int top, bool onlyMissing, bool batch, CancellationToken ct)
    {
        if (top < 1)
        {
            await Console.Error.WriteLineAsync("--top must be >= 1.");
            return 2;
        }

        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var stage = new AllergenStage(_staging, provider.GetRequiredService<Application.Translation.Allergens.IProductAllergenDrafter>(), Console.Out);
        var summary = await stage.RunAsync(db, top, onlyMissing, batch, ct);
        AllergenStage.Print(summary, Console.Out);
        if (summary.Drafted > 0)
        {
            Console.WriteLine("A running API keeps the catalogue in memory: call POST /api/v1/admin/catalogue/reload (Admin) after reviewers confirm allergens.");
        }

        return summary.Stopped ? 1 : 0;
    }

    public async Task<int> ExportAllergensAsync(string? target, string? outPath, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var (file, skipped) = await AllergenTransfer.ExportAsync(db, DateTime.UtcNow, ct);
        var path = Path.GetFullPath(outPath ?? AllergenTransfer.DefaultPath());
        await AllergenTransfer.WriteFileAsync(path, file, ct);
        Console.WriteLine($"Exported {file.Header.Products:N0} confirmed products to {path}. Skipped {skipped:N0} confirmed products with no ExternalId.");
        return 0;
    }

    public async Task<int> ImportAllergensAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? AllergenTransfer.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"File not found: {path}");
            return 2;
        }

        AllergenFile file;
        try
        {
            file = await AllergenTransfer.ReadFileAsync(path, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await AllergenTransfer.ImportAsync(db, file, dryRun, DateTime.UtcNow, ct);
        summary.Print(Console.Out, dryRun);
        if (!dryRun && summary.Applied > 0)
        {
            Console.WriteLine("A running API keeps the catalogue in memory: call POST /api/v1/admin/catalogue/reload (Admin) so it picks up the confirmed allergens.");
        }

        return 0;
    }

    // ------------------------------------------------------------------ nutrition matching

    public async Task<int> MatchNutritionAsync(string? target, Nutrition.MatchOptions options, CancellationToken ct)
    {
        if (options.Top < 1)
        {
            await Console.Error.WriteLineAsync("--top must be >= 1.");
            return 2;
        }

        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var matcher = options.Ai ? provider.GetRequiredService<Application.Translation.Nutrition.IProductNutritionMatcher>() : null;
        var stage = new Nutrition.NutritionMatchStage(_staging, matcher, Console.Out);
        var summary = await stage.RunAsync(db, options, ct);
        Nutrition.NutritionMatchStage.Print(summary, options, Console.Out);
        return summary.Stopped ? 1 : 0;
    }

    // ------------------------------------------------------------------ nutrition calculation and servings verification

    public async Task<int> CalcNutritionAsync(string? target, bool all, bool stale, string? slug, bool dryRun, CancellationToken ct)
    {
        var chosen = (all ? 1 : 0) + (stale ? 1 : 0) + (string.IsNullOrWhiteSpace(slug) ? 0 : 1);
        if (chosen > 1)
        {
            await Console.Error.WriteLineAsync("Use only one of --all, --stale and --recipe.");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var scope = all ? Nutrition.CalcScope.All : !string.IsNullOrWhiteSpace(slug) ? Nutrition.CalcScope.Recipe : Nutrition.CalcScope.Stale;
        return await Nutrition.CalcNutritionCommand.RunAsync(db, scope, slug, dryRun, _staging.Root, Console.Out, ct);
    }

    public async Task<int> VerifyServingsAsync(string? target, string scope, bool batch, bool dryRun, int? limit, CancellationToken ct)
    {
        if (!Servings.ServingsScope.IsValid(scope))
        {
            await Console.Error.WriteLineAsync("--scope must be kaggle, gotvach-default or all.");
            return 2;
        }

        if (limit is < 1)
        {
            await Console.Error.WriteLineAsync("--limit must be >= 1.");
            return 2;
        }

        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var staging = new Servings.ServingsStaging(_staging);
        var stage = new Servings.ServingsVerifyStage(
            staging,
            provider.GetRequiredService<Application.Translation.Nutrition.IRecipeServingsVerifier>(),
            new Infrastructure.Persistence.Stores.NutritionInputReader(db),
            settings,
            Console.Out);
        var summary = await stage.RunAsync(db, scope, batch, dryRun, limit, ct);
        Servings.ServingsVerifyStage.Print(summary, dryRun, Console.Out);
        if (!dryRun)
        {
            await Servings.ServingsApplyStage.WriteReportAsync(staging, staging.Answers.LoadAll().Values, ct);
            Console.WriteLine($"Report: {staging.ReportPath}");
        }

        return summary.Stopped ? 1 : 0;
    }

    public async Task<int> ApplyServingsAsync(string? target, bool dryRun, CancellationToken ct, bool highConfidenceOnly = false)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var staging = new Servings.ServingsStaging(_staging);
        var summary = await Servings.ServingsApplyStage.RunAsync(db, staging, dryRun, Console.Out, ct, highConfidenceOnly);
        Servings.ServingsApplyStage.Print(summary, dryRun, staging.ReportPath, Console.Out);
        return summary.Refused ? 1 : 0;
    }

    public async Task<int> ExportServingsAsync(string? target, string? outPath, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var file = await Servings.ServingsTransfer.ExportAsync(db, new Servings.ServingsStaging(_staging), ct);
        var path = Path.GetFullPath(outPath ?? Servings.ServingsTransfer.DefaultPath());
        await Servings.ServingsTransfer.WriteFileAsync(path, file, ct);
        Console.WriteLine($"Exported {file.Count:N0} verified servings to {path}.");
        return 0;
    }

    public async Task<int> ImportServingsAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? Servings.ServingsTransfer.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"{path} does not exist.");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await Servings.ServingsTransfer.ImportAsync(db, path, dryRun, ct);
        Servings.ServingsTransfer.Print(summary, dryRun, Console.Out);
        return 0;
    }

    public async Task<int> DeriveUnitWeightsAsync(string? target, int top, bool dryRun, bool noDonor, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await Nutrition.UnitWeightStage.RunAsync(db, top, dryRun, ct, noDonor);
        Nutrition.UnitWeightStage.Print(summary, dryRun, Console.Out);
        var reportPath = Path.Combine(_staging.Root, "unit-weights-report.csv");
        Nutrition.UnitWeightStage.WriteReport(summary, reportPath);
        Console.Out.WriteLine("  report: " + reportPath);
        return 0;
    }

    public async Task<int> ExportNutritionMappingsAsync(string? target, string? outPath, bool dryRun, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var (file, skipped) = await Nutrition.NutritionMappingTransfer.ExportAsync(db, DateTime.UtcNow, ct);
        var path = Path.GetFullPath(outPath ?? Nutrition.NutritionMappingTransfer.DefaultPath());
        if (dryRun)
        {
            var withFood = file.Products.Count(p => p.Food is not null);
            Console.WriteLine($"Dry run: would export {file.Header.Products:N0} products ({withFood:N0} with a confirmed food, {file.Products.Count(p => p.Density is not null):N0} with a density, {file.Products.Sum(p => p.UnitWeights?.Count ?? 0):N0} unit weights) to {path}. Skipped {skipped:N0} with no ExternalId. Nothing written.");
            return 0;
        }

        await Nutrition.NutritionMappingTransfer.WriteFileAsync(path, file, ct);
        Console.WriteLine($"Exported {file.Header.Products:N0} products to {path}. Skipped {skipped:N0} with no ExternalId.");
        return 0;
    }

    public async Task<int> ImportNutritionMappingsAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? Nutrition.NutritionMappingTransfer.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"File not found: {path}");
            return 2;
        }

        Nutrition.NutritionMappingFile file;
        try
        {
            file = await Nutrition.NutritionMappingTransfer.ReadFileAsync(path, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await Nutrition.NutritionMappingTransfer.ImportAsync(db, file, dryRun, DateTime.UtcNow, ct);
        summary.Print(Console.Out, dryRun);
        return 0;
    }

    // ------------------------------------------------------------------ final-weight labels

    public async Task<int> ClassifyYieldGroupsAsync(string? target, bool ai, bool dryRun, CancellationToken ct)
    {
        // The AI is only built when it will be called.
        await using var provider = ai && !dryRun ? BuildAi() : null;
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var classifier = provider?.GetRequiredService<Application.Translation.Nutrition.IYieldGroupClassifier>();
        return await new Nutrition.YieldGroupStage(_staging, classifier, Console.Out).RunAsync(db, ai, dryRun, ct);
    }

    public async Task<int> ClassifyDishTypesAsync(string? target, bool ai, bool highMediumOnly, bool dryRun, CancellationToken ct)
    {
        await using var provider = ai && !dryRun ? BuildAi() : null;
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var classifier = provider?.GetRequiredService<Application.Translation.Nutrition.IDishTypeClassifier>();
        return await new Nutrition.DishTypeStage(_staging, classifier, Console.Out).RunAsync(db, ai, highMediumOnly, dryRun, ct);
    }

    public async Task<int> CompareLabelsAsync(string? target, string model, string? outDir, CancellationToken ct)
    {
        await using var provider = BuildAi();
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var classifiers = await provider.GetRequiredService<Application.Translation.Nutrition.ILabelClassifierPinning>().CreateAsync(model, ct);
        var output = Path.GetFullPath(outDir ?? Path.Combine(_staging.Root, "compare"));
        return await new Nutrition.CompareLabelsStage(classifiers, Console.Out).RunAsync(db, output, ct);
    }

    public async Task<int> ApplyLabelConsensusAsync(string? target, string? inDir, bool dryRun, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var input = Path.GetFullPath(inDir ?? Path.Combine(ImporterSettings.RepositoryRoot(), ".local", "importer", "compare"));
        return await new Nutrition.ApplyLabelConsensusStage(Console.Out).RunAsync(db, input, dryRun, ct);
    }

    public async Task<int> ExportNutritionReviewsAsync(string? target, string? outPath, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var items = await new Infrastructure.Persistence.Stores.RecipeNutritionReviewStore(db).ReadAcceptedAsync(ct);
        var path = Path.GetFullPath(outPath ?? Nutrition.NutritionReviewTransferFile.DefaultPath());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = Nutrition.NutritionReviewTransferFile.Create(items, DateTime.UtcNow);
        await File.WriteAllBytesAsync(path, Nutrition.NutritionReviewTransferFile.Serialize(file), ct);
        Console.WriteLine($"Exported {file.Header.Recipes:N0} nutrition reviews to {path}.");
        return 0;
    }

    public async Task<int> ImportNutritionReviewsAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? Nutrition.NutritionReviewTransferFile.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"File not found: {path}");
            return 2;
        }

        IReadOnlyList<Application.Abstractions.Nutrition.RecipeReviewTransfer> items;
        try
        {
            items = Nutrition.NutritionReviewTransferFile.Deserialize(await File.ReadAllBytesAsync(path, ct));
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var result = await new Infrastructure.Persistence.Stores.RecipeNutritionReviewStore(db).ImportAcceptedAsync(items, dryRun, ct);
        Nutrition.NutritionReviewTransferFile.Print(Console.Out, result, dryRun);
        if (!dryRun && result.Changed > 0)
        {
            Console.WriteLine("A running API keeps the catalogue in memory: call POST /api/v1/admin/catalogue/reload (Admin) so it picks up the accepted reviews.");
        }

        return 0;
    }

    public async Task<int> ExportDishTypesAsync(string? target, string? outPath, CancellationToken ct)
    {
        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var file = await Nutrition.DishTypeTransfer.ExportAsync(db, DateTime.UtcNow, ct);
        var path = Path.GetFullPath(outPath ?? Nutrition.DishTypeTransfer.DefaultPath());
        await Nutrition.DishTypeTransfer.WriteFileAsync(path, file, ct);
        Console.WriteLine($"Exported {file.Header.Recipes:N0} dish types to {path}.");
        return 0;
    }

    public async Task<int> ImportDishTypesAsync(string? target, string? inPath, bool dryRun, CancellationToken ct)
    {
        var path = Path.GetFullPath(inPath ?? Nutrition.DishTypeTransfer.DefaultPath());
        if (!File.Exists(path))
        {
            await Console.Error.WriteLineAsync($"File not found: {path}");
            return 2;
        }

        Nutrition.DishTypeFile file;
        try
        {
            file = await Nutrition.DishTypeTransfer.ReadFileAsync(path, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var summary = await Nutrition.DishTypeTransfer.ImportAsync(db, file, dryRun, DateTime.UtcNow, ct);
        summary.Print(Console.Out, dryRun);
        return 0;
    }

    private FridgeForkDbContext OpenTarget(string? target)
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(target ?? settings.TargetConnectionString);
        var db = new FridgeForkDbContext(options.Options);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        return db;
    }

    private static async Task<string?> PendingMigrationsAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        return pending.Count > 0
            ? $"The target database has pending migrations ({string.Join(", ", pending)}). Run 'dotnet ef database update' first."
            : null;
    }

    public async Task<int> SelectAsync(int count, bool topUp, string? reportPath, CancellationToken ct)
    {
        var catalogue = await ReadAsync(ct);
        var classified = _staging.ClassifiedRecipes.LoadAll();
        if (classified.Count == 0)
        {
            Console.Error.WriteLine("Nothing is classified yet. Run 'classify' first.");
            return 2;
        }

        var pool = Pool.Build(catalogue, poolSize: 0).Select(r => r.ExternalId).ToList();
        var failures = _staging.Failures();
        var dead = failures.All
            .Where(f => f.Stage is StageNames.TranslateRecipes && (f.Permanent || f.Attempts >= AiStageRunner.MaxAttempts))
            .Select(f => f.Unit.Split('|')[0])
            .ToHashSet(StringComparer.Ordinal);

        var previous = _staging.LoadSelection();
        var keep = topUp && previous is not null ? previous.Keys.Where(k => !dead.Contains(k)).ToList() : [];
        var result = SelectionBuilder.Build(catalogue, classified, pool, count, keep, dead, topUp);
        _staging.SaveSelection(result.File);

        var path = Path.GetFullPath(reportPath ?? Path.Combine(ImporterSettings.RepositoryRoot(), "db", "inventory", "selection-report.md"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, result.Report, new UTF8Encoding(false), ct);

        Console.WriteLine(string.Create(Inv, $"Selected {result.File.Keys.Count:N0} recipes (requested {count:N0}; {classified.Count:N0} classified; {dead.Count:N0} excluded as failed{(topUp ? $"; kept {keep.Count:N0} from the previous selection" : string.Empty)})."));
        Console.WriteLine($"Report written to {path}");
        return 0;
    }

    public async Task<int> TranslateAsync(int? limit, bool resetFailures, bool instant, CancellationToken ct)
    {
        if (RequireSelection() is not { } selection)
        {
            return 2;
        }

        await using var provider = BuildAi();
        var catalogue = await ReadAsync(ct);
        if (instant)
        {
            return await Stages(provider).TranslateAsync(catalogue, selection, limit, resetFailures, ct);
        }

        var stage = new BatchTranslateStage(_staging, provider.GetRequiredService<IBatchTranslationService>(), Console.Out);
        return await stage.RunAsync(catalogue, selection, limit, resetFailures, ct);
    }

    public async Task<int> LoadAsync(string? target, int? limit, bool dryRun, bool classifyDiets, CancellationToken ct)
    {
        if (RequireSelection() is not { } selection)
        {
            return 2;
        }

        var catalogue = await ReadAsync(ct);
        var plan = LoadPlanner.Build(catalogue, _staging, selection, limit);
        Console.WriteLine(string.Create(Inv, $"Selected {selection.Keys.Count:N0}; complete and loadable: {plan.Recipes.Count:N0}."));
        foreach (var (reason, n) in plan.NotLoaded)
        {
            Console.WriteLine(string.Create(Inv, $"  not loaded, {reason}: {n:N0}"));
        }

        if (plan.ProductsWithoutTranslation > 0 || plan.ProductsWithoutClassification > 0)
        {
            Console.WriteLine(string.Create(Inv, $"  products without an EN/FI draft: {plan.ProductsWithoutTranslation:N0}; without a category: {plan.ProductsWithoutClassification:N0} (loaded anyway; fix in review)."));
        }

        if (dryRun)
        {
            Console.WriteLine(string.Create(Inv, $"Dry run: would upsert {plan.Products.Count:N0} products and {plan.Recipes.Count:N0} recipes ({plan.Recipes.Sum(r => r.Mapped.Ingredients.Count):N0} ingredient lines, {plan.Recipes.Sum(r => r.Bg.Steps.Count):N0} steps x 3 languages)."));
            return 0;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var stopwatch = Stopwatch.StartNew();
        var result = await new CatalogueLoader(db, Console.Out).LoadAsync(plan.Products, plan.Recipes, ct);
        Console.WriteLine(string.Create(Inv, $"Products: {result.ProductsInserted:N0} inserted, {result.ProductsUpdated:N0} updated, {result.ProductsUnchanged:N0} unchanged."));
        Console.WriteLine(string.Create(Inv, $"Recipes:  {result.RecipesInserted:N0} inserted, {result.RecipesUpdated:N0} updated, {result.RecipesFrozen:N0} frozen (reviewed, structure kept), {result.RecipesUnchanged:N0} unchanged."));
        Console.WriteLine(string.Create(Inv, $"Done in {stopwatch.Elapsed:mm\\:ss}."));

        if (classifyDiets)
        {
            // Opt-in: the diet stage makes AI calls (paid with a real provider), so load never starts it unasked.
            db.ChangeTracker.Clear();
            await using var provider = BuildAi();
            var summary = await new DietStages(_staging, provider.GetRequiredService<ICatalogueClassifier>(), Console.Out).RunAsync(db, all: false, limit: null, resetFailures: false, ct);
            DietStages.Print(summary, Console.Out);
            return summary.Stopped ? 1 : 0;
        }

        var (products, recipes) = await DietStages.CountUnclassifiedAsync(db, ct);
        if (products > 0 || recipes > 0)
        {
            Console.WriteLine(string.Create(Inv, $"Diet classification pending: {products:N0} products, {recipes:N0} recipes. Run 'classify-diets' (or load with --classify-diets)."));
        }

        return 0;
    }

    /// <summary>
    /// Targeted import: brings the named source recipes through classify, (optional cuisine override), translate and load,
    /// in one run. Instant translation (a handful of recipes does not need the provider batch flow). Idempotent: staged
    /// results are reused, the loader upserts by ExternalId. The ids are also added to the selection file (append only).
    /// </summary>
    public async Task<int> ImportIdsAsync(IReadOnlyList<string> ids, string? cuisineOption, string? target, bool dryRun, bool resetFailures, bool classifyDiets, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            await Console.Error.WriteLineAsync("Give at least one source recipe id with --ids.");
            return 2;
        }

        string? cuisine = null;
        if (cuisineOption is not null)
        {
            cuisine = TargetedImport.ParseCuisine(cuisineOption);
            if (cuisine is null)
            {
                await Console.Error.WriteLineAsync($"Unknown cuisine '{cuisineOption}'. Known: {string.Join(", ", ClassificationVocabulary.Cuisine.All)}.");
                return 2;
            }
        }

        var catalogue = await ReadAsync(ct);
        var resolution = TargetedImport.Resolve(catalogue, ids);
        Console.WriteLine(string.Create(Inv, $"Requested {ids.Count:N0} ids; importable {resolution.Recipes.Count:N0}; skipped {resolution.Skipped.Count:N0}."));
        foreach (var (id, reason) in resolution.Skipped)
        {
            Console.WriteLine($"  skipped {id}: {reason}");
        }

        var selection = new SelectionFile(resolution.Recipes.Count, resolution.Recipes.Select(r => r.ExternalId).ToList());
        var classifiedNow = _staging.ClassifiedRecipes.LoadAll();
        var translatedNow = _staging.RecipeTranslations.LoadAll();
        Console.WriteLine(string.Create(Inv,
            $"Already classified: {resolution.Recipes.Count(r => classifiedNow.ContainsKey(r.ExternalId)):N0}; with EN and FI drafts: {resolution.Recipes.Count(r => translatedNow.ContainsKey(r.ExternalId + "|en") && translatedNow.ContainsKey(r.ExternalId + "|fi")):N0}."));
        if (dryRun)
        {
            Console.WriteLine($"Dry run: would classify, translate and load these recipes{(cuisine is null ? string.Empty : $" with cuisine {cuisine}")}. No AI calls, nothing written.");
            return 0;
        }

        if (resolution.Recipes.Count == 0)
        {
            return 2;
        }

        _staging.SaveSelection(TargetedImport.AddToSelection(_staging.LoadSelection(), selection.Keys));

        await using (var provider = BuildAi())
        {
            var stages = Stages(provider);
            if (await stages.ClassifyRecipesAsync(resolution.Recipes, resetFailures, ct) != 0)
            {
                return 1;
            }

            if (cuisine is not null)
            {
                var changed = TargetedImport.ApplyCuisine(_staging, resolution.Recipes, cuisine);
                Console.WriteLine($"Cuisine {cuisine}: set on {changed:N0} recipes (appended to the classification staging file; the AI result before it is kept).");
            }

            if (await stages.TranslateAsync(catalogue, selection, limit: null, resetFailures, ct) != 0)
            {
                return 1;
            }
        }

        var plan = LoadPlanner.Build(catalogue, _staging, selection, limit: null);
        var loadable = plan.Recipes.Select(r => r.Mapped.ExternalId).ToHashSet(StringComparer.Ordinal);
        Console.WriteLine(string.Create(Inv, $"Complete and loadable: {plan.Recipes.Count:N0} of {resolution.Recipes.Count:N0}."));
        foreach (var (reason, n) in plan.NotLoaded)
        {
            Console.WriteLine(string.Create(Inv, $"  not loaded, {reason}: {n:N0}"));
        }

        var failures = _staging.Failures();
        foreach (var recipe in resolution.Recipes.Where(r => !loadable.Contains(r.ExternalId)))
        {
            var why = failures.All.Where(f => f.Unit.Split('|')[0] == recipe.ExternalId).Select(f => $"{f.Stage}/{f.Unit}: {f.Reason} - {f.Detail}").ToList();
            Console.WriteLine($"  not loaded {recipe.ExternalId}: {(why.Count == 0 ? "see reasons above" : string.Join(" | ", why))}");
        }

        if (plan.Recipes.Count == 0)
        {
            return 1;
        }

        await using var db = OpenTarget(target);
        if (await PendingMigrationsAsync(db, ct) is { } pendingError)
        {
            await Console.Error.WriteLineAsync(pendingError);
            return 2;
        }

        var result = await new CatalogueLoader(db, Console.Out).LoadAsync(plan.Products, plan.Recipes, ct);
        Console.WriteLine(string.Create(Inv, $"Products: {result.ProductsInserted:N0} inserted, {result.ProductsUpdated:N0} updated, {result.ProductsUnchanged:N0} unchanged."));
        Console.WriteLine(string.Create(Inv, $"Recipes:  {result.RecipesInserted:N0} inserted, {result.RecipesUpdated:N0} updated, {result.RecipesFrozen:N0} frozen (reviewed, structure kept), {result.RecipesUnchanged:N0} unchanged."));

        if (cuisine is not null)
        {
            // The loader keeps an admin-Confirmed cuisine; an explicit --cuisine is an operator decision and wins.
            db.ChangeTracker.Clear();
            var forced = await CuisineOverride.ApplyAsync(db, loadable, ClassificationCodes.StoredCuisine(cuisine), ct);
            Console.WriteLine(string.Create(Inv, $"Cuisine override {cuisine}: {forced:N0} loaded recipes changed after the load (e.g. admin-confirmed ones)."));
        }

        if (classifyDiets)
        {
            db.ChangeTracker.Clear();
            await using var provider = BuildAi();
            var summary = await new DietStages(_staging, provider.GetRequiredService<ICatalogueClassifier>(), Console.Out).RunAsync(db, all: false, limit: null, resetFailures: false, ct);
            DietStages.Print(summary, Console.Out);
            return summary.Stopped ? 1 : 0;
        }

        var (products, recipes) = await DietStages.CountUnclassifiedAsync(db, ct);
        if (products > 0 || recipes > 0)
        {
            Console.WriteLine(string.Create(Inv, $"Diet classification pending: {products:N0} products, {recipes:N0} recipes. Run 'classify-diets' (or import-ids with --classify-diets)."));
        }

        return plan.Recipes.Count == resolution.Recipes.Count && resolution.Skipped.Count == 0 ? 0 : 1;
    }

    public async Task<int> StatusAsync(string? reportPath, CancellationToken ct)
    {
        var catalogue = await ReadAsync(ct);
        var selection = _staging.LoadSelection();
        var failures = _staging.Failures();
        var sb = new StringBuilder();
        sb.AppendLine("# Import run status");
        sb.AppendLine();
        sb.AppendLine("Counts only; no recipe text. Generated by `dotnet run --project src/FridgeFork.Importer -- status`.");
        sb.AppendLine();

        var rejected = catalogue.RejectedNames;
        var affected = catalogue.Recipes.Count(r => r.UnmappedIngredientLines > 0);
        sb.AppendLine("## Gate 1: unmapped ingredients");
        sb.AppendLine();
        sb.AppendLine(string.Create(Inv, $"- Unmapped ingredient names: **{rejected.Count:N0}**, used by {rejected.Sum(r => r.LineCount):N0} lines in {affected:N0} recipes (those recipes are not in the Quality pool)."));
        sb.AppendLine();
        sb.AppendLine("## Stages");
        sb.AppendLine();
        sb.AppendLine($"- Classified recipes: {_staging.ClassifiedRecipes.LoadAll().Count:N0}; classified products: {_staging.ClassifiedProducts.LoadAll().Count:N0}");
        sb.AppendLine($"- Selected: {selection?.Keys.Count ?? 0:N0}");
        var translated = _staging.RecipeTranslations.LoadAll().Keys;
        sb.AppendLine($"- Recipe drafts: EN {translated.Count(k => k.EndsWith("|en", StringComparison.Ordinal)):N0}, FI {translated.Count(k => k.EndsWith("|fi", StringComparison.Ordinal)):N0}");
        var productKeys = _staging.ProductTranslations.LoadAll().Keys;
        sb.AppendLine($"- Product drafts: EN {productKeys.Count(k => k.EndsWith("|en", StringComparison.Ordinal)):N0}, FI {productKeys.Count(k => k.EndsWith("|fi", StringComparison.Ordinal)):N0}");
        if (selection is not null)
        {
            var plan = LoadPlanner.Build(catalogue, _staging, selection, limit: null);
            sb.AppendLine(string.Create(Inv, $"- Complete and loadable: **{plan.Recipes.Count:N0}**"));
            foreach (var (reason, n) in plan.NotLoaded)
            {
                sb.AppendLine(string.Create(Inv, $"  - not loadable, {reason}: {n:N0}"));
            }
        }

        sb.AppendLine(File.Exists(ShopHintStage.StateFile(_staging))
            ? "- Shop hints: a batch is open (run `draft-shop-hints` to poll it)"
            : "- Shop hints: no open batch");
        sb.AppendLine();
        sb.AppendLine("## Failures");
        sb.AppendLine();
        var groups = failures.All.GroupBy(f => (f.Stage, f.Reason, f.Permanent)).OrderBy(g => g.Key.Stage, StringComparer.Ordinal).ThenBy(g => g.Key.Reason, StringComparer.Ordinal).ToList();
        if (groups.Count == 0)
        {
            sb.AppendLine("None.");
        }

        foreach (var g in groups)
        {
            sb.AppendLine(string.Create(Inv, $"- {g.Key.Stage}: {g.Key.Reason}{(g.Key.Permanent ? " (permanent)" : $", {g.Count(f => f.Attempts >= AiStageRunner.MaxAttempts)} of {g.Count()} out of attempts")}: {g.Count():N0}"));
        }

        foreach (var line in CsvImportRunner.StatusLines(settings.StagingDirectory))
        {
            sb.AppendLine(line);
        }

        Console.Write(sb.ToString());
        if (reportPath is not null)
        {
            var path = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(false), ct);
            Console.WriteLine($"Report written to {path}");
        }

        return 0;
    }

    private static void PrintUnmapped(MappedCatalogue catalogue)
    {
        var rejected = catalogue.RejectedNames;
        Console.WriteLine(string.Create(Inv,
            $"Unmapped ingredient names (Gate 1): {rejected.Count:N0}, used by {rejected.Sum(r => r.LineCount):N0} lines in {catalogue.Recipes.Count(r => r.UnmappedIngredientLines > 0):N0} recipes."));
    }
}
