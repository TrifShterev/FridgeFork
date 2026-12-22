using System.Globalization;
using System.Text;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>Which recipes <c>calc-nutrition</c> works on.</summary>
internal enum CalcScope
{
    /// <summary>Every recipe that is not soft-deleted.</summary>
    All,

    /// <summary>Stale rows, rows of an older calculator version, and recipes without a row (the worker's queue).</summary>
    Stale,

    /// <summary>One recipe by slug.</summary>
    Recipe,
}

/// <summary>
/// <c>calc-nutrition [--all | --stale | --recipe &lt;slug&gt;] [--dry-run]</c> (nutrition plan M6): runs <see cref="NutritionRecalculationService"/> and writes
/// the report <c>.local/importer/nutrition-calc-report.csv</c> (next to the nutrition staging folder, not inside it).
/// </summary>
internal static class CalcNutritionCommand
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string ReportPath(string stagingRoot) => Path.Combine(stagingRoot, "nutrition-calc-report.csv");

    public static async Task<int> RunAsync(FridgeForkDbContext db, CalcScope scope, string? slug, bool dryRun, string stagingRoot, TextWriter log, CancellationToken ct)
    {
        List<Guid> ids;
        switch (scope)
        {
            case CalcScope.Recipe:
                var id = await db.Recipes.AsNoTracking().Where(r => r.Slug == slug).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
                if (id is null)
                {
                    await log.WriteLineAsync($"No recipe with the slug '{slug}'.");
                    return 2;
                }

                ids = [id.Value];
                break;
            case CalcScope.Stale:
                ids = await db.Recipes.AsNoTracking()
                    .Where(r => r.DeletedAt == null)
                    .Where(r => !db.RecipeNutrition.Any(n => n.RecipeId == r.Id)
                        || db.RecipeNutrition.Any(n => n.RecipeId == r.Id && (n.IsStale || n.CalcVersion < NutritionCalculator.Version)))
                    .OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(ct);
                break;
            default:
                ids = await db.Recipes.AsNoTracking().Where(r => r.DeletedAt == null).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(ct);
                break;
        }

        var sources = new Dictionary<Guid, ContentSource>(ids.Count);
        foreach (var chunk in ids.Chunk(2000))
        {
            foreach (var row in await db.Recipes.AsNoTracking().Where(r => chunk.Contains(r.Id)).Select(r => new { r.Id, r.ContentSource }).ToListAsync(ct))
            {
                sources[row.Id] = row.ContentSource;
            }
        }

        var trigger = scope switch { CalcScope.All => NutritionTrigger.Import, CalcScope.Stale => NutritionTrigger.Mapping, _ => NutritionTrigger.Admin };
        await log.WriteLineAsync(string.Create(Inv, $"calc-nutrition ({scope}{(dryRun ? ", dry run: nothing is written" : string.Empty)}): {ids.Count:N0} recipes, calculator version {NutritionCalculator.Version}."));
        var collector = new NutritionStatsCollector(sources);
        var run = await NutritionRecalculationService.RunAsync(new NutritionInputReader(db), new RecipeNutritionStore(db), CookingYieldTableLoader.Load(), ids, trigger, dryRun, collector, ct, NutritionRecalculationHooks.Writing(log));
        db.ChangeTracker.Clear();

        var names = await ProductNamesAsync(db, collector.Blockers.Keys, ct);
        var path = ReportPath(stagingRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, BuildCsv(collector, names), new UTF8Encoding(false), ct);

        Print(run, collector, names, path, log);
        return run.Failed > 0 ? 1 : 0;
    }

    private static async Task<Dictionary<Guid, string>> ProductNamesAsync(FridgeForkDbContext db, IEnumerable<Guid> productIds, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var chunk in productIds.Chunk(2000))
        {
            var rows = await db.Products.AsNoTracking()
                .Where(p => chunk.Contains(p.Id))
                .Select(p => new { p.Id, Translations = p.Translations.Select(t => new { t.Lang, t.Name }).ToList() })
                .ToListAsync(ct);
            foreach (var row in rows)
            {
                var bg = row.Translations.FirstOrDefault(t => t.Lang == Language.Bg)?.Name;
                var en = row.Translations.FirstOrDefault(t => t.Lang == Language.En)?.Name;
                names[row.Id] = string.Join(" | ", new[] { en, bg }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
            }
        }

        return names;
    }

    private static string Describe(NutritionStatsCollector.Blocker blocker)
    {
        var parts = blocker.Reasons.OrderByDescending(r => r.Value).ThenBy(r => r.Key.Reason)
            .Take(3)
            .Select(r => r.Key.Unit is { } unit ? $"{r.Key.Reason}({unit}) x{r.Value}" : $"{r.Key.Reason} x{r.Value}");
        return string.Join("; ", parts) + "; match=" + blocker.MatchStatus;
    }

    private static string BuildCsv(NutritionStatsCollector stats, IReadOnlyDictionary<Guid, string> names)
    {
        var csv = new StringBuilder();
        csv.AppendLine("section,key,name,detail,n1,n2,n3");
        foreach (var ((source, status), n) in stats.Status.OrderBy(p => p.Key.Source).ThenByDescending(p => p.Key.Status))
        {
            csv.AppendLine(Row("status", source.ToString(), status.ToString(), string.Empty, n));
        }

        foreach (var (source, n) in stats.NeedsReview.OrderBy(p => p.Key))
        {
            csv.AppendLine(Row("needs_review", source.ToString(), string.Empty, string.Empty, n));
        }

        foreach (var (rule, n) in stats.PlausibilityRules.OrderByDescending(p => p.Value))
        {
            csv.AppendLine(Row("plausibility_rule", rule.ToString(), string.Empty, string.Empty, n));
        }

        foreach (var (reason, (lines, recipes)) in stats.Reasons.OrderByDescending(p => p.Value.Recipes))
        {
            csv.AppendLine(Row("exclusion_reason", reason.ToString(), string.Empty, string.Empty, lines, recipes));
        }

        // Review order: the products that block the most recipes first (sole = recipes this product alone keeps from a value).
        var ranked = stats.Blockers
            .OrderByDescending(b => b.Value.Recipes).ThenByDescending(b => b.Value.SoleBlocker).ThenBy(b => b.Key)
            .Take(1000)
            .ToList();
        foreach (var (productId, blocker) in ranked)
        {
            csv.AppendLine(Row("top_blocker", productId.ToString("D", Inv), names.GetValueOrDefault(productId, string.Empty), Describe(blocker), blocker.Recipes, blocker.SoleBlocker, blocker.UnavailableRecipes));
        }

        return csv.ToString();
    }

    private static string Row(string section, string key, string name, string detail, int n1, int n2 = 0, int n3 = 0) =>
        string.Join(',', Escape(section), Escape(key), Escape(name), Escape(detail), n1.ToString(Inv), n2.ToString(Inv), n3.ToString(Inv));

    private static string Escape(string value) =>
        value.Length > 0 && value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    private static void Print(NutritionRecalculationRun run, NutritionStatsCollector stats, IReadOnlyDictionary<Guid, string> names, string path, TextWriter w)
    {
        w.WriteLine(string.Create(Inv, $"Calculated {run.Calculated:N0} of {run.Requested:N0} recipes (failed {run.Failed:N0}, missing {run.Missing:N0})."));
        w.WriteLine("Status per content source:");
        foreach (var source in stats.Status.Keys.Select(k => k.Source).Distinct().Order())
        {
            long Of(NutritionStatus s) => stats.Status.GetValueOrDefault((source, s));
            var total = Enum.GetValues<NutritionStatus>().Sum(Of);
            w.WriteLine(string.Create(Inv,
                $"  {source,-8} {total,7:N0}   High {Of(NutritionStatus.High),6:N0}   Medium {Of(NutritionStatus.Medium),6:N0}   Low {Of(NutritionStatus.Low),6:N0}   Unavailable {Of(NutritionStatus.Unavailable),6:N0}   NeedsReview {stats.NeedsReview.GetValueOrDefault(source),5:N0}"));
        }

        if (stats.PlausibilityRules.Count > 0)
        {
            w.WriteLine("Plausibility issues (recipes): " + string.Join(", ", stats.PlausibilityRules.OrderByDescending(p => p.Value).Select(p => string.Create(Inv, $"{p.Key} {p.Value:N0}"))));
        }

        w.WriteLine("Exclusion reasons (lines / recipes): " + string.Join(", ", stats.Reasons.OrderByDescending(p => p.Value.Recipes).Select(p => string.Create(Inv, $"{p.Key} {p.Value.Lines:N0}/{p.Value.Recipes:N0}"))));
        w.WriteLine("Top blockers (products that keep the most recipes from a value; sole = recipes in which it is the only excluded product, so one fix completes them):");
        w.WriteLine("    recipes     sole  unavail  product, reason");
        foreach (var (productId, blocker) in stats.Blockers.OrderByDescending(b => b.Value.Recipes).ThenByDescending(b => b.Value.SoleBlocker).ThenBy(b => b.Key).Take(25))
        {
            w.WriteLine(string.Create(Inv, $"  {blocker.Recipes,8:N0} {blocker.SoleBlocker,8:N0} {blocker.UnavailableRecipes,8:N0}  {names.GetValueOrDefault(productId, productId.ToString("D", Inv))}: {Describe(blocker)}"));
        }

        w.WriteLine($"Report: {path}");
    }
}
