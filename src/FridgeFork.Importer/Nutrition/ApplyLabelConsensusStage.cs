using System.Globalization;
using System.Text;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>Which consensus rule an item of the compare-labels reports falls under.</summary>
internal enum ConsensusCase
{
    Agree,
    AgreeLow,
    Disagree,
    OnlyStored,
    OnlyPinned,
    Neither,
    PinnedHigh,
    PinnedNotHigh,
    NotSent,
}

/// <summary>The consensus of the routed model (CSV columns gemma*) and the pinned model (gpt*). Pure; a null label = none to write.</summary>
internal static class LabelConsensus
{
    /// <summary>
    /// Recipes: the same type from both is High unless either was low; a differing or missing second opinion keeps the first type as
    /// Low; the second model alone is Low. A Low AI label is ignored by the reader.
    /// </summary>
    public static (ConsensusCase Case, Label<DishType> Target) DishTypeOf(
        DishType? gemma, LabelConfidence? gemmaConfidence, DishType? gpt, LabelConfidence? gptConfidence)
    {
        static Label<DishType> Ai(DishType value, LabelConfidence confidence) => Label<DishType>.Of(value, LabelSource.Ai, confidence);

        if (gemma is { } stored)
        {
            if (gpt is null)
            {
                return (ConsensusCase.OnlyStored, Ai(stored, LabelConfidence.Low));
            }

            if (gpt != stored)
            {
                return (ConsensusCase.Disagree, Ai(stored, LabelConfidence.Low));
            }

            return gemmaConfidence == LabelConfidence.High && gptConfidence == LabelConfidence.High
                ? (ConsensusCase.Agree, Ai(stored, LabelConfidence.High))
                : (ConsensusCase.AgreeLow, Ai(stored, LabelConfidence.Low));
        }

        return gpt is { } pinned
            ? (ConsensusCase.OnlyPinned, Ai(pinned, LabelConfidence.Low))
            : (ConsensusCase.Neither, Label<DishType>.None);
    }

    /// <summary>Products: only a high-confidence group of the pinned model is written; otherwise the stored label stays.</summary>
    public static (ConsensusCase Case, Label<YieldGroup> Target) YieldGroupOf(YieldGroup? gpt, LabelConfidence? gptConfidence) =>
        gpt is { } group && gptConfidence == LabelConfidence.High
            ? (ConsensusCase.PinnedHigh, Label<YieldGroup>.Of(group, LabelSource.Ai, LabelConfidence.High))
            : (ConsensusCase.PinnedNotHigh, Label<YieldGroup>.None);
}

/// <summary>
/// <c>apply-label-consensus [--in] [--dry-run]</c>: writes the consensus of the two label reports of compare-labels. Rows match by
/// ExternalId. Only empty and Ai labels are written (never Rule or Admin). Labels only: no timestamp, no nutrition row. Idempotent.
/// No AI call.
/// </summary>
internal sealed class ApplyLabelConsensusStage(TextWriter log)
{
    private const int Slice = 1000;

    /// <summary>The pinned model was never asked (compare-labels stopped early): the stored label stays as it is.</summary>
    private const string NotSent = "NOT-SENT";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Change<T>(Guid Id, Label<T> Target)
        where T : struct, Enum;

    public async Task<int> RunAsync(FridgeForkDbContext db, string inDir, bool dryRun, CancellationToken ct)
    {
        // Both files are read and validated before anything is written.
        var dishRows = Read(Path.Combine(inDir, "labels-dish-types.csv"), "externalId", "gemmaType", "gemmaConfidence", "gptType", "gptConfidence");
        var yieldRows = Read(Path.Combine(inDir, "labels-yield-groups.csv"), "externalId", "gptGroup", "gptConfidence");

        await WarnIfStoppedEarlyAsync(Path.Combine(inDir, "summary.txt"), ct);

        var recipes = (await db.Recipes.AsNoTracking()
                .Where(r => r.DeletedAt == null)
                .Select(r => new { r.Id, r.ExternalId, r.DishType, r.DishTypeSource, r.DishTypeConfidence })
                .ToListAsync(ct))
            .ToDictionary(r => r.Id, r => (r.ExternalId, Label: new Label<DishType>(r.DishType, r.DishTypeSource, r.DishTypeConfidence)));
        var products = (await (from p in db.ProductNutritionProfiles.AsNoTracking()
                               join x in db.Products.AsNoTracking() on p.ProductId equals x.Id
                               select new { p.ProductId, x.ExternalId, p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence })
                .ToListAsync(ct))
            .ToDictionary(p => p.ProductId, p => (p.ExternalId, Label: new Label<YieldGroup>(p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence)));

        var recipeChanges = await PlanAsync(
            "Recipes (dish type)",
            dishRows,
            recipes.Where(r => r.Value.ExternalId is not null).ToDictionary(r => r.Value.ExternalId!, r => (r.Key, r.Value.Label), StringComparer.Ordinal),
            cells => cells[3] == NotSent
                ? (ConsensusCase.NotSent, Label<DishType>.None)
                : LabelConsensus.DishTypeOf(Value<DishType>(cells[1]), Confidence(cells[2]), Value<DishType>(cells[3]), Confidence(cells[4])));
        var productChanges = await PlanAsync(
            "Products (yield group)",
            yieldRows,
            products.Where(p => p.Value.ExternalId is not null).ToDictionary(p => p.Value.ExternalId!, p => (p.Key, p.Value.Label), StringComparer.Ordinal),
            cells => cells[1] == NotSent
                ? (ConsensusCase.NotSent, Label<YieldGroup>.None)
                : LabelConsensus.YieldGroupOf(Value<YieldGroup>(cells[1]), Confidence(cells[2])));

        var dishLabels = recipes.ToDictionary(r => r.Key, r => r.Value.Label);
        var groupLabels = products.ToDictionary(p => p.Key, p => p.Value.Label);
        await PrintCoverageAsync(db, "before", dishLabels, groupLabels, ct);

        if (dryRun)
        {
            foreach (var change in recipeChanges)
            {
                dishLabels[change.Id] = change.Target;
            }

            foreach (var change in productChanges)
            {
                groupLabels[change.Id] = change.Target;
            }

            await PrintCoverageAsync(db, "after (projected)", dishLabels, groupLabels, ct);
            await log.WriteLineAsync(string.Create(Inv, $"Dry run: would change {recipeChanges.Count:N0} recipes and {productChanges.Count:N0} profiles. Nothing written."));
            return 0;
        }

        var (changedRecipes, changedProducts) = await SaveAsync(db, recipeChanges, productChanges, ct);
        await log.WriteLineAsync(string.Create(Inv, $"Changed {changedRecipes:N0} recipes and {changedProducts:N0} profiles (labels only; no nutrition rows marked stale)."));

        var storedDish = await db.Recipes.AsNoTracking().Where(r => r.DeletedAt == null)
            .Select(r => new { r.Id, r.DishType, r.DishTypeSource, r.DishTypeConfidence })
            .ToDictionaryAsync(r => r.Id, r => new Label<DishType>(r.DishType, r.DishTypeSource, r.DishTypeConfidence), ct);
        var storedGroups = await db.ProductNutritionProfiles.AsNoTracking()
            .Select(p => new { p.ProductId, p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence })
            .ToDictionaryAsync(p => p.ProductId, p => new Label<YieldGroup>(p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence), ct);
        await PrintCoverageAsync(db, "after", storedDish, storedGroups, ct);
        return 0;
    }

    private async Task WarnIfStoppedEarlyAsync(string path, CancellationToken ct)
    {
        const string prefix = "stopped early:";
        if (!File.Exists(path))
        {
            return;
        }

        var line = (await File.ReadAllLinesAsync(path, ct)).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        var reason = line?[prefix.Length..].Trim();
        if (reason is not null && reason != "no")
        {
            await log.WriteLineAsync($"WARNING: compare-labels stopped early ({reason}). The report is partial; items never sent keep their stored label.");
        }
    }

    private async Task<List<Change<T>>> PlanAsync<T>(
        string title,
        IReadOnlyList<string[]> rows,
        Dictionary<string, (Guid Id, Label<T> Current)> stored,
        Func<string[], (ConsensusCase Case, Label<T> Target)> consensus)
        where T : struct, Enum
    {
        var cases = new SortedDictionary<ConsensusCase, (int Items, int Changes)>();
        var changes = new List<Change<T>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unmatched = 0;
        var kept = 0;
        foreach (var cells in rows)
        {
            if (!stored.TryGetValue(cells[0], out var item) || !seen.Add(cells[0]))
            {
                unmatched++;
                continue;
            }

            if (item.Current.Source is not (null or LabelSource.Ai))
            {
                kept++;
                continue;
            }

            var (kind, target) = consensus(cells);
            var change = target.Value is not null && target != item.Current;
            var count = cases.GetValueOrDefault(kind);
            cases[kind] = (count.Items + 1, count.Changes + (change ? 1 : 0));
            if (change)
            {
                changes.Add(new Change<T>(item.Id, target));
            }
        }

        await log.WriteLineAsync(string.Create(Inv,
            $"{title}: {rows.Count:N0} report rows; skipped {kept:N0} with a Rule or Admin label, {unmatched:N0} unmatched or duplicate ExternalId."));
        foreach (var (kind, count) in cases)
        {
            await log.WriteLineAsync(string.Create(Inv, $"  {kind,-14} {count.Items,6:N0} items, {count.Changes,6:N0} to change"));
        }

        return changes;
    }

    private static async Task<(int Recipes, int Products)> SaveAsync(
        FridgeForkDbContext db, List<Change<DishType>> recipes, List<Change<YieldGroup>> products, CancellationToken ct)
    {
        var changedRecipes = 0;
        var changedProducts = 0;
        foreach (var group in recipes.GroupBy(c => c.Target))
        {
            var (value, source, confidence) = (group.Key.Value, group.Key.Source, group.Key.Confidence);
            foreach (var slice in group.Select(c => c.Id).Chunk(Slice))
            {
                var ids = slice.ToList();
                changedRecipes += await db.Recipes
                    .Where(r => ids.Contains(r.Id) && (r.DishTypeSource == null || r.DishTypeSource == LabelSource.Ai))
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(r => r.DishType, value).SetProperty(r => r.DishTypeSource, source).SetProperty(r => r.DishTypeConfidence, confidence), ct);
            }
        }

        foreach (var group in products.GroupBy(c => c.Target))
        {
            var (value, source, confidence) = (group.Key.Value, group.Key.Source, group.Key.Confidence);
            foreach (var slice in group.Select(c => c.Id).Chunk(Slice))
            {
                var ids = slice.ToList();
                changedProducts += await db.ProductNutritionProfiles
                    .Where(p => ids.Contains(p.ProductId) && (p.YieldGroupSource == null || p.YieldGroupSource == LabelSource.Ai))
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(p => p.YieldGroup, value).SetProperty(p => p.YieldGroupSource, source).SetProperty(p => p.YieldGroupConfidence, confidence), ct);
            }
        }

        return (changedRecipes, changedProducts);
    }

    /// <summary>
    /// Over the High/Medium recipes and their required lines. "Can get an estimate" looks at the labels only (liquid dishes and
    /// no-cook dishes with a dry starch are out), not at the other conditions of the calculator.
    /// </summary>
    private async Task PrintCoverageAsync(
        FridgeForkDbContext db,
        string when,
        Dictionary<Guid, Label<DishType>> dishTypes,
        Dictionary<Guid, Label<YieldGroup>> groups,
        CancellationToken ct)
    {
        var scope = (await DishTypeStage.HighOrMediumAsync(db, ct)).Where(dishTypes.ContainsKey).ToHashSet();
        var lines = (await (from i in db.RecipeIngredients.AsNoTracking()
                            join n in db.RecipeNutrition.AsNoTracking() on i.RecipeId equals n.RecipeId
                            where !i.IsOptional && (n.Status == NutritionStatus.High || n.Status == NutritionStatus.Medium)
                            select new { i.RecipeId, i.ProductId }).ToListAsync(ct))
            .Where(l => scope.Contains(l.RecipeId))
            .ToList();

        YieldGroup? Group(Guid productId) =>
            groups.TryGetValue(productId, out var g) ? NutritionLabel.Effective(g.Value, g.Source, g.Confidence) : null;

        var starch = lines.Where(l => Group(l.ProductId) is { } g && CookingYieldTable.IsDryStarch(g)).Select(l => l.RecipeId).ToHashSet();
        var typed = 0;
        var estimable = 0;
        foreach (var id in scope)
        {
            var label = dishTypes[id];
            if (NutritionLabel.Effective(label.Value, label.Source, label.Confidence) is not { } type)
            {
                continue;
            }

            typed++;
            if (!CookingYieldTable.IsLiquidDish(type) && !(type == DishType.NoCook && starch.Contains(id)))
            {
                estimable++;
            }
        }

        var used = lines.Select(l => l.ProductId).Distinct().ToList();
        await log.WriteLineAsync(string.Create(Inv,
            $"Coverage {when}: High/Medium recipes {scope.Count:N0}, with an effective dish type {typed:N0}, can get an estimate {estimable:N0}; products used {used.Count:N0}, with an effective group {used.Count(p => Group(p) is not null):N0}."));
    }

    /// <summary>The named columns of a report, in the order asked for.</summary>
    private static List<string[]> Read(string path, params string[] columns)
    {
        var lines = NcphaTable.ParseCsv(File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF'));
        var header = lines.Count > 0 ? lines[0] : [];
        var indexes = columns.Select(c => header.IndexOf(c)).ToArray();
        if (indexes.Any(i => i < 0))
        {
            throw new InvalidDataException($"{path}: missing one of the columns {string.Join(", ", columns)}.");
        }

        return lines.Skip(1)
            .Where(cells => cells.Count > 1 || cells[0].Length > 0)
            .Select(cells => cells.Count == header.Count
                ? indexes.Select(i => cells[i]).ToArray()
                : throw new InvalidDataException($"{path}: a row has {cells.Count} cells, expected {header.Count}."))
            .ToList();
    }

    private static T? Value<T>(string cell)
        where T : struct, Enum =>
        cell is "" or "unknown" or "FAILED" ? null
        : Enum.TryParse<T>(cell, out var value) && Enum.IsDefined(value) ? value
        : throw new InvalidDataException($"Unknown {typeof(T).Name} in a label report: {cell}");

    private static LabelConfidence? Confidence(string cell) =>
        Enum.TryParse<LabelConfidence>(cell, out var value) ? value : null;
}
