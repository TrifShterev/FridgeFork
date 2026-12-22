using System.Globalization;
using System.Text;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// <c>classify-yield-groups [--ai] [--dry-run]</c> (final-weight plan section 2.6): the rules over every ProductNutritionProfile, then with
/// --ai the model for what they cannot place. Admin labels are never touched. Idempotent; AI answers are saved slice by slice.
/// </summary>
internal sealed class YieldGroupStage(Staging staging, IYieldGroupClassifier? classifier, TextWriter log)
{
    private const int Slice = 500;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal sealed class Row
    {
        public required Guid ProductId { get; init; }

        public string? ExternalId { get; init; }

        public string? Bg { get; init; }

        public string? En { get; init; }

        public required string Category { get; init; }

        public string? Food { get; init; }

        public required YieldRuleResult Rule { get; init; }

        public Label<YieldGroup> Current { get; init; }

        public Label<YieldGroup> Next { get; set; }

        public int Lines { get; set; }
    }

    public async Task<int> RunAsync(FridgeForkDbContext db, bool ai, bool dryRun, CancellationToken ct)
    {
        var rows = await ReadAsync(db, ct);
        foreach (var row in rows)
        {
            row.Next = LabelPolicy.AfterRules(row.Current, row.Rule.Group);
        }

        if (dryRun)
        {
            var path = Path.Combine(staging.Root, "classify-yield-groups.csv");
            await WriteCsvAsync(path, rows, ct);
            await log.WriteLineAsync($"Dry run: nothing is written to the database. Report: {path}");
        }
        else
        {
            var changed = await SaveAsync(db, rows.Where(r => r.Next != r.Current).ToList(), ct);
            await log.WriteLineAsync(string.Create(Inv, $"Rules: {changed.Count:N0} profiles changed (no nutrition rows marked stale; run calc-nutrition --all to apply)."));
        }

        var unlabelled = rows.Where(r => LabelPolicy.NeedsAi(r.Next)).OrderByDescending(r => r.Lines).ThenBy(r => r.ProductId).ToList();
        var stopped = false;
        if (ai && dryRun)
        {
            await log.WriteLineAsync(string.Create(Inv, $"Dry run: would send {unlabelled.Count:N0} products to the AI in {Math.Ceiling(unlabelled.Count / (double)YieldGroupLimits.ChunkSize):N0} calls."));
        }
        else if (ai && unlabelled.Count > 0)
        {
            stopped = await AskAsync(db, unlabelled, ct);
        }

        await PrintAsync(db, rows, ct);
        return stopped ? 1 : 0;
    }

    /// <summary>The effective group of every product as it would be after the rules (also what the dish-type rules see).</summary>
    internal static async Task<Dictionary<Guid, YieldGroup>> EffectiveGroupsAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var groups = new Dictionary<Guid, YieldGroup>();
        foreach (var row in await ReadAsync(db, ct))
        {
            var next = LabelPolicy.AfterRules(row.Current, row.Rule.Group);
            if (NutritionLabel.Effective(next.Value, next.Source, next.Confidence) is { } group)
            {
                groups[row.ProductId] = group;
            }
        }

        return groups;
    }

    internal static async Task<List<Row>> ReadAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var products = await (from p in db.ProductNutritionProfiles.AsNoTracking()
                              join x in db.Products.AsNoTracking() on p.ProductId equals x.Id
                              select new
                              {
                                  p.ProductId,
                                  x.ExternalId,
                                  x.Category,
                                  p.FoodNutritionId,
                                  p.DefaultAmountGrams,
                                  p.PortionGramsPerServing,
                                  p.YieldGroup,
                                  p.YieldGroupSource,
                                  p.YieldGroupConfidence,
                              }).ToListAsync(ct);

        var names = (await db.Products.AsNoTracking()
            .SelectMany(p => p.Translations.Select(t => new { p.Id, t.Lang, t.Name }))
            .ToListAsync(ct))
            .ToLookup(t => t.Id);

        var foodNames = (await (from n in db.Set<FoodNutritionName>().AsNoTracking()
                                where !n.IsAlias && db.ProductNutritionProfiles.Any(p => p.FoodNutritionId == n.FoodNutritionId)
                                select new { n.FoodNutritionId, n.Lang, n.Name })
            .ToListAsync(ct))
            .ToLookup(n => n.FoodNutritionId);

        var lines = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);

        var rows = new List<Row>(products.Count);
        foreach (var p in products.OrderBy(p => p.ProductId))
        {
            string? Name(Language lang) => names[p.ProductId].FirstOrDefault(t => t.Lang == lang && !string.IsNullOrWhiteSpace(t.Name))?.Name;
            string? food = null;
            if (p.FoodNutritionId is { } foodId)
            {
                var candidates = foodNames[foodId].OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
                food = (candidates.FirstOrDefault(n => n.Lang == Language.En) ?? candidates.FirstOrDefault(n => n.Lang == Language.Bg))?.Name;
            }

            var bg = Name(Language.Bg);
            var en = Name(Language.En);
            rows.Add(new Row
            {
                ProductId = p.ProductId,
                ExternalId = p.ExternalId,
                Bg = bg,
                En = en,
                Category = p.Category.ToString(),
                Food = food,
                Rule = YieldGroupRules.Classify(new YieldGroupRuleInput(bg, en, p.Category, food, p.DefaultAmountGrams, p.PortionGramsPerServing)),
                Current = new Label<YieldGroup>(p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence),
                Lines = lines.GetValueOrDefault(p.ProductId),
            });
        }

        return rows;
    }

    /// <summary>
    /// Writes <see cref="Row.Next"/>; a profile an admin labelled meanwhile is left alone. Returns the changed product ids.
    /// Deliberately leaves <c>UpdatedAt</c> and the recipes' nutrition rows alone: a group changes no dish type, and the input hash
    /// covers the effective group of every recipe that has one.
    /// </summary>
    private static async Task<List<Guid>> SaveAsync(FridgeForkDbContext db, IReadOnlyList<Row> rows, CancellationToken ct)
    {
        var changed = new List<Guid>(rows.Count);
        foreach (var slice in rows.Chunk(Slice))
        {
            var byId = slice.ToDictionary(r => r.ProductId);
            var ids = byId.Keys.ToList();
            var profiles = await db.ProductNutritionProfiles.Where(p => ids.Contains(p.ProductId)).ToListAsync(ct);
            foreach (var profile in profiles.Where(p => p.YieldGroupSource != LabelSource.Admin))
            {
                var next = byId[profile.ProductId].Next;
                profile.YieldGroup = next.Value;
                profile.YieldGroupSource = next.Source;
                profile.YieldGroupConfidence = next.Confidence;
                changed.Add(profile.ProductId);
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return changed;
    }

    /// <summary>What the model sees of a product.</summary>
    internal static YieldGroupInput ToInput(string key, Row row) =>
        new(key, row.Bg ?? row.En ?? "?", row.En, row.Category, row.Food, null);

    private async Task<bool> AskAsync(FridgeForkDbContext db, List<Row> rows, CancellationToken ct)
    {
        if (classifier is null)
        {
            throw new InvalidOperationException("--ai needs the classifier service.");
        }

        var sent = 0;
        var labelled = 0;
        var unknown = 0;
        var failed = 0;
        var reasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var slice in rows.Chunk(Slice))
            {
                var byKey = slice.ToDictionary(r => r.ProductId.ToString("D", Inv), StringComparer.Ordinal);
                sent += byKey.Count;
                var result = await classifier.ClassifyAsync(
                    byKey.Select(p => ToInput(p.Key, p.Value)).ToList(), ct);
                var toSave = new List<Row>();
                foreach (var label in result.Items)
                {
                    if (!byKey.TryGetValue(label.Key, out var row))
                    {
                        continue;
                    }

                    if (label.YieldGroup is not { } group)
                    {
                        unknown++;
                        continue;
                    }

                    row.Next = Label<YieldGroup>.Of(group, LabelSource.Ai, LabelPolicy.ConfidenceOf(label.Confidence));
                    toSave.Add(row);
                }

                failed += result.Failures.Count;
                foreach (var failure in result.Failures)
                {
                    reasons[failure.Reason.ToString()] = reasons.GetValueOrDefault(failure.Reason.ToString()) + 1;
                }

                var changed = await SaveAsync(db, toSave, ct);
                labelled += changed.Count;
                await log.WriteLineAsync(string.Create(Inv, $"  AI: {labelled:N0} labelled, {unknown:N0} unknown, {failed:N0} failed so far ({sent:N0} sent)."));
            }
        }
        catch (AiBudgetExceededException ex)
        {
            await log.WriteLineAsync($"AI budget exceeded; stopping. Run again to resume: {ex.Message}");
            return true;
        }
        finally
        {
            if (reasons.Count > 0)
            {
                await log.WriteLineAsync("  AI failures by reason: " + string.Join(", ", reasons.Select(r => string.Create(Inv, $"{r.Key} {r.Value:N0}"))));
            }
        }

        return false;
    }

    private async Task PrintAsync(FridgeForkDbContext db, List<Row> rows, CancellationToken ct)
    {
        await log.WriteLineAsync(string.Create(Inv, $"classify-yield-groups: {rows.Count:N0} profiles, {rows.Count(r => r.Next.Value is not null):N0} with a group, {rows.Count(r => r.Next.Value is null):N0} unresolved."));
        foreach (var g in rows.Where(r => r.Next.Value is not null).GroupBy(r => (r.Next.Value, r.Next.Source)).OrderBy(g => g.Key.Value).ThenBy(g => g.Key.Source))
        {
            await log.WriteLineAsync(string.Create(Inv, $"  {g.Key.Value,-16} {g.Key.Source,-5} {g.Count(),6:N0} products {g.Sum(r => r.Lines),8:N0} lines"));
        }

        // Coverage over the lines of the recipes whose nutrition is High or Medium (the estimate candidates).
        var used = await (from i in db.RecipeIngredients.AsNoTracking()
                          join n in db.RecipeNutrition.AsNoTracking() on i.RecipeId equals n.RecipeId
                          join r in db.Recipes.AsNoTracking() on i.RecipeId equals r.Id
                          where r.DeletedAt == null && !i.IsOptional && (n.Status == NutritionStatus.High || n.Status == NutritionStatus.Medium)
                          select new { i.RecipeId, i.ProductId }).ToListAsync(ct);
        var grouped = rows.Where(r => r.Next.Value is not null).Select(r => r.ProductId).ToHashSet();
        var products = used.Select(u => u.ProductId).Distinct().ToList();
        var recipes = used.GroupBy(u => u.RecipeId).ToList();
        if (products.Count > 0)
        {
            var p = products.Count(grouped.Contains);
            var l = used.Count(u => grouped.Contains(u.ProductId));
            var complete = recipes.Count(g => g.All(u => grouped.Contains(u.ProductId)));
            await log.WriteLineAsync(string.Create(Inv,
                $"  coverage (High/Medium recipes): products {p:N0}/{products.Count:N0} = {100.0 * p / products.Count:0.0} %, lines {100.0 * l / used.Count:0.0} %, recipes with every line grouped {complete:N0}/{recipes.Count:N0} = {100.0 * complete / recipes.Count:0.0} %."));
        }

        var unresolved = rows.Where(r => r.Next.Value is null).ToList();
        await log.WriteLineAsync("  unresolved by category: " + string.Join("; ", unresolved.GroupBy(r => r.Category).OrderByDescending(g => g.Count()).Take(10).Select(g => string.Create(Inv, $"{g.Key} {g.Count():N0} ({g.Sum(r => r.Lines):N0} lines)"))));
        await log.WriteLineAsync("  most used unresolved: " + string.Join("; ", unresolved.OrderByDescending(r => r.Lines).Take(25).Select(r => string.Create(Inv, $"{r.Bg} / {r.En} ({r.Lines:N0})"))));
    }

    private static async Task WriteCsvAsync(string path, List<Row> rows, CancellationToken ct)
    {
        var csv = new StringBuilder("productId,externalId,nameBg,nameEn,category,food,ruleGroup,rule,currentGroup,currentSource,lines\n");
        foreach (var r in rows.OrderByDescending(r => r.Lines).ThenBy(r => r.ProductId))
        {
            csv.Append(ReportCsv.Row(r.ProductId.ToString("D", Inv), r.ExternalId, r.Bg, r.En, r.Category, r.Food, r.Rule.Group?.ToString(), r.Rule.Rule,
                r.Current.Value?.ToString(), r.Current.Source?.ToString(), r.Lines.ToString(Inv)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, csv.ToString(), new UTF8Encoding(true), ct);
    }

    internal static class ReportCsv
    {
        public static string Row(params string?[] cells) => string.Join(',', cells.Select(Escape)) + "\n";

        private static string Escape(string? value) =>
            value is null ? string.Empty
            : value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
