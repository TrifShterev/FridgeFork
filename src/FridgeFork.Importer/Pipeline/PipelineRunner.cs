using System.Diagnostics;
using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The verbs of the import run: classify, select, rewrite, translate, load, status, purge-original.</summary>
internal sealed class PipelineRunner(ImporterSettings settings)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly Staging _staging = new(settings.StagingDirectory);

    // ------------------------------------------------------------------ AI wiring

    private ServiceProvider BuildAi()
    {
        var services = new ServiceCollection();
        services.AddAi(settings.Configuration);
        var provider = services.BuildServiceProvider();
        var ai = provider.GetRequiredService<IOptions<AiOptions>>().Value;
        Console.WriteLine(ai.Provider == AiProvider.Fake
            ? "AI provider: Fake (no real calls)."
            : $"AI provider: {ai.Provider}, model {ai.Model}. REAL CALLS: the daily cap is {ai.Gemini.MaxRequestsPerDay:N0} requests per run, {ai.Gemini.RequestsPerMinute} per minute.");
        Console.WriteLine($"Staging folder: {_staging.Root}");
        return provider;
    }

    private AiStages Stages(ServiceProvider provider) => new(
        _staging,
        provider.GetRequiredService<ICatalogueClassifier>(),
        provider.GetRequiredService<IRecipeRewriter>(),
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
            .Where(f => f.Stage is StageNames.Rewrite or StageNames.TranslateRecipes && (f.Permanent || f.Attempts >= AiStageRunner.MaxAttempts))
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

    public async Task<int> RewriteAsync(int? limit, bool resetFailures, CancellationToken ct)
    {
        if (RequireSelection() is not { } selection)
        {
            return 2;
        }

        await using var provider = BuildAi();
        var catalogue = await ReadAsync(ct);
        return await Stages(provider).RewriteAsync(catalogue, selection, limit, resetFailures, ct);
    }

    public async Task<int> TranslateAsync(int? limit, bool resetFailures, CancellationToken ct)
    {
        if (RequireSelection() is not { } selection)
        {
            return 2;
        }

        await using var provider = BuildAi();
        var catalogue = await ReadAsync(ct);
        return await Stages(provider).TranslateAsync(catalogue, selection, limit, resetFailures, ct);
    }

    public async Task<int> LoadAsync(string? target, int? limit, bool dryRun, CancellationToken ct)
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

        var connectionString = target ?? settings.TargetConnectionString;
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(connectionString);
        await using var db = new FridgeForkDbContext(options.Options);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
        {
            await Console.Error.WriteLineAsync($"The target database has pending migrations ({string.Join(", ", pending)}). Run 'dotnet ef database update' first.");
            return 2;
        }

        var legacy = await CountLegacyAsync(db, ct);
        if (legacy > 0)
        {
            Console.WriteLine(string.Create(Inv, $"WARNING: the target holds {legacy:N0} catalogue recipes from the earlier original-text load. Run 'purge-original --confirm' to remove them."));
        }

        var stopwatch = Stopwatch.StartNew();
        var result = await new CatalogueLoader(db, Console.Out).LoadAsync(plan.Products, plan.Recipes, ct);
        Console.WriteLine(string.Create(Inv, $"Products: {result.ProductsInserted:N0} inserted, {result.ProductsUpdated:N0} updated, {result.ProductsUnchanged:N0} unchanged."));
        Console.WriteLine(string.Create(Inv, $"Recipes:  {result.RecipesInserted:N0} inserted, {result.RecipesUpdated:N0} updated, {result.RecipesFrozen:N0} frozen (reviewed, structure kept), {result.RecipesUnchanged:N0} unchanged."));
        Console.WriteLine(string.Create(Inv, $"Done in {stopwatch.Elapsed:mm\\:ss}."));
        return 0;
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
        sb.AppendLine($"- Rewritten: {_staging.Rewrites.LoadAll().Count:N0}");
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

    /// <summary>
    /// Removes catalogue recipes that hold original source text, i.e. rows from the first loader: Origin = Catalogue
    /// and a SourceHash without the "r1:" stamp. Rows loaded by this pipeline, products, and every non-catalogue recipe
    /// stay. Dry by default; --confirm deletes inside one transaction (a foreign key from user data aborts it).
    /// </summary>
    public async Task<int> PurgeOriginalAsync(string? target, bool confirm, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(target ?? settings.TargetConnectionString, enableRetryOnFailure: false);
        await using var db = new FridgeForkDbContext(options.Options);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));

        var legacy = await CountLegacyAsync(db, ct);
        Console.WriteLine(string.Create(Inv, $"Catalogue recipes holding original text (no '{CatalogueLoader.StampPrefix}' stamp): {legacy:N0}."));
        if (legacy == 0 || !confirm)
        {
            Console.WriteLine(legacy == 0 ? "Nothing to remove." : "Dry run. Pass --confirm to delete them.");
            return 0;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ids = db.Recipes.Where(r => r.Origin == Origin.Catalogue && (r.SourceHash == null || !r.SourceHash.StartsWith(CatalogueLoader.StampPrefix)));
        await db.RecipeTranslations.Where(t => ids.Select(r => r.Id).Contains(t.RecipeId)).ExecuteDeleteAsync(ct);
        var deleted = await ids.ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        Console.WriteLine(string.Create(Inv, $"Deleted {deleted:N0} recipes (with their ingredients, steps and translations)."));
        return 0;
    }

    private static Task<int> CountLegacyAsync(FridgeForkDbContext db, CancellationToken ct) =>
        db.Recipes.CountAsync(r => r.Origin == Origin.Catalogue && (r.SourceHash == null || !r.SourceHash.StartsWith(CatalogueLoader.StampPrefix)), ct);

    private static void PrintUnmapped(MappedCatalogue catalogue)
    {
        var rejected = catalogue.RejectedNames;
        Console.WriteLine(string.Create(Inv,
            $"Unmapped ingredient names (Gate 1): {rejected.Count:N0}, used by {rejected.Sum(r => r.LineCount):N0} lines in {catalogue.Recipes.Count(r => r.UnmappedIngredientLines > 0):N0} recipes."));
    }
}
