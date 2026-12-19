using System.Globalization;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

internal sealed record MatchOptions(int Top, bool Ai, bool Batch, bool OnlyUnmatched, bool DryRun);

/// <summary>The open nutrition-match batch: the exact request (so a later run polls with the identical one) and what each candidate key means.</summary>
internal sealed record NutritionMatchBatchState(
    string BatchId,
    List<ProductNutritionInput> Inputs,
    Dictionary<string, List<MatchCandidateRef>> Candidates,
    DateTimeOffset SubmittedAt);

internal sealed record MatchCandidateRef(string Key, Guid FoodId, int Score);

/// <summary>Counts of one match-nutrition run.</summary>
internal sealed class MatchSummary
{
    public int Selected;
    public int SkippedProtected;
    public int SkippedHandled;
    public int Exact;
    public int Synonym;
    public int NoCandidate;
    public int ForAi;
    public int AiPicked;
    public int AiNone;
    public int AiLow;
    public int Failed;
    public int Pending;
    public int CallsEstimate;
    public bool Stopped;
    public Dictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);
    public List<(string Name, int Lines)> NoCandidateTop { get; } = [];
    public int LinesTotal;
    public long LinesInSelection;
    public long LinesWithFood;

    public void Fail(string reason, int n = 1)
    {
        Failures[reason] = Failures.GetValueOrDefault(reason) + n;
        Failed += n;
    }
}

/// <summary>
/// match-nutrition (plan M2/M3): deterministic candidates first (exact and synonym names, then all tokens, then the head word), then
/// an optional AI chooser for the rest. Writes Suggested rows only, never over Confirmed or Admin-reviewed profiles. Idempotent.
/// </summary>
internal sealed class NutritionMatchStage(Staging staging, IProductNutritionMatcher? matcher, TextWriter log)
{
    private const int AiPage = 100;

    private static string StateDir(Staging s) => Path.Combine(s.Root, "nutrition");

    private string StatePath => Path.Combine(StateDir(staging), "match-batch.json");

    public static string NoCandidatePath(Staging s) => Path.Combine(StateDir(s), "no-candidate.csv");

    private sealed record Pending(Guid ProductId, ProductNutritionInput Input, List<MatchCandidateRef> Candidates);

    public async Task<MatchSummary> RunAsync(FridgeForkDbContext db, MatchOptions options, CancellationToken ct)
    {
        var summary = new MatchSummary();
        try
        {
            if (options.Ai && options.Batch && !options.DryRun && LoadState() is { } open)
            {
                await log.WriteLineAsync($"Open nutrition-match batch {open.BatchId} ({open.Inputs.Count:N0} products).");
                await ResolveAsync(db, open, summary, options.DryRun, ct);
                return summary;
            }

            var index = await NutritionFoodIndex.LoadAsync(db, ct);
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Index: {index.Foods.Count:N0} usable foods (not retired, not energy-flagged, with energy)."));

            var usage = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
            summary.LinesTotal = usage.Values.Sum();
            var products = await db.Products.AsNoTracking()
                .Where(p => p.Status == ProductStatus.Active && p.Translations.Any(t => t.Name != ""))
                .Select(p => new { p.Id, p.Category, Translations = p.Translations.Select(t => new { t.Lang, t.Name, t.Synonyms }).ToList() })
                .ToListAsync(ct);
            var selected = products
                .OrderByDescending(p => usage.GetValueOrDefault(p.Id))
                .ThenBy(p => p.Id)
                .Take(options.Top)
                .ToList();
            summary.Selected = selected.Count;
            summary.LinesInSelection = selected.Sum(p => (long)usage.GetValueOrDefault(p.Id));

            var profiles = await db.ProductNutritionProfiles.ToDictionaryAsync(p => p.ProductId, ct);
            var now = DateTime.UtcNow;
            var pending = new List<Pending>();
            var noCandidate = new List<(Guid Id, string Name, int Lines)>();
            var written = 0;
            foreach (var p in selected)
            {
                profiles.TryGetValue(p.Id, out var profile);
                if (IsProtected(profile))
                {
                    summary.SkippedProtected++;
                    continue;
                }

                if (options.OnlyUnmatched && profile is not null && profile.MatchStatus != NutritionMatchStatus.Unmatched)
                {
                    summary.SkippedHandled++;
                    continue;
                }

                var names = BuildNames(p.Translations.Select(t => (t.Lang, t.Name, (IReadOnlyList<string>)t.Synonyms)));
                var ranked = index.Search(names);
                if (ranked.Count == 0)
                {
                    summary.NoCandidate++;
                    noCandidate.Add((p.Id, DisplayName(p.Translations.Select(t => (t.Lang, t.Name))), usage.GetValueOrDefault(p.Id)));
                    continue;
                }

                if (index.IsUnambiguousExact(ranked))
                {
                    var top = ranked[0];
                    if (top.Tier == MatchTier.Exact)
                    {
                        summary.Exact++;
                    }
                    else
                    {
                        summary.Synonym++;
                    }

                    if (!options.DryRun)
                    {
                        var row = GetOrAdd(db, profiles, p.Id, now);
                        Suggest(row, index.Foods[top.FoodIndex].Id, top.Tier == MatchTier.Exact ? NutritionMatchMethod.Exact : NutritionMatchMethod.Synonym, top.BaseScore, null, null, now);
                        if (++written % 500 == 0)
                        {
                            await db.SaveChangesAsync(ct);
                        }
                    }

                    continue;
                }

                summary.ForAi++;
                pending.Add(BuildPending(index, p.Id, p.Category, p.Translations.Select(t => (t.Lang, t.Name, (IReadOnlyList<string>)t.Synonyms)), ranked));
            }

            if (!options.DryRun)
            {
                await db.SaveChangesAsync(ct);
            }

            summary.CallsEstimate = (int)Math.Ceiling(pending.Count / (double)ProductNutritionLimits.ChunkSize);
            summary.NoCandidateTop.AddRange(noCandidate.OrderByDescending(c => c.Lines).Take(25).Select(c => (c.Name, c.Lines)));
            WriteNoCandidateCsv(noCandidate);
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"Deterministic: {summary.Exact:N0} exact, {summary.Synonym:N0} synonym, {summary.ForAi:N0} left for the AI chooser, {summary.NoCandidate:N0} with no candidate{(options.DryRun ? " (dry run, nothing written)" : string.Empty)}."));

            if (options.Ai && pending.Count > 0)
            {
                if (options.DryRun)
                {
                    await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Dry run: would send {pending.Count:N0} products in {summary.CallsEstimate:N0} calls of up to {ProductNutritionLimits.ChunkSize}."));
                }
                else if (matcher is null)
                {
                    throw new InvalidOperationException("--ai needs the matcher service.");
                }
                else if (options.Batch)
                {
                    pending = pending.Take(ProductNutritionLimits.MaxProductsPerBatch).ToList();
                    await SubmitAsync(db, pending, summary, ct);
                }
                else
                {
                    foreach (var page in pending.Chunk(AiPage))
                    {
                        var result = await matcher.MatchAsync(page.Select(x => x.Input).ToList(), ct);
                        var map = page.ToDictionary(x => x.Input.Key, StringComparer.Ordinal);
                        await ApplyAsync(db, result, map.ToDictionary(k => k.Key, v => v.Value.Candidates, StringComparer.Ordinal), summary, ct);
                        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  stored page: picked {summary.AiPicked:N0}, none {summary.AiNone:N0} so far."));
                    }
                }
            }

            await FillCoverageAsync(db, usage, summary, ct);
        }
        catch (AiBudgetExceededException ex)
        {
            summary.Stopped = true;
            await log.WriteLineAsync($"AI budget exceeded; stopping. Re-run with --only-unmatched to resume: {ex.Message}");
        }

        return summary;
    }

    // ---------------------------------------------------------------- build

    private static bool IsProtected(ProductNutritionProfile? p) =>
        p is not null && (p.MatchStatus == NutritionMatchStatus.Confirmed || p.MatchMethod == NutritionMatchMethod.Admin || p.ReviewedAt is not null);

    private static ProductNutritionProfile GetOrAdd(FridgeForkDbContext db, Dictionary<Guid, ProductNutritionProfile> profiles, Guid productId, DateTime now)
    {
        if (!profiles.TryGetValue(productId, out var row))
        {
            row = new ProductNutritionProfile { ProductId = productId, UpdatedAt = now };
            db.ProductNutritionProfiles.Add(row);
            profiles[productId] = row;
        }

        return row;
    }

    private static void Suggest(ProductNutritionProfile row, Guid? foodId, NutritionMatchMethod method, int? score, string? confidence, string? reason, DateTime now)
    {
        row.FoodNutritionId = foodId;
        row.MatchStatus = foodId is null ? NutritionMatchStatus.NoMatch : NutritionMatchStatus.Suggested;
        row.MatchMethod = method;
        row.MatchScore = score;
        row.AiConfidence = confidence;
        row.AiReason = reason;
        row.UpdatedAt = now;
    }

    internal static ProductNames BuildNames(IEnumerable<(Language Lang, string Name, IReadOnlyList<string> Synonyms)> translations)
    {
        var list = translations.ToList();
        IReadOnlyList<string> Primary(Language l) => list.Where(t => t.Lang == l && !string.IsNullOrWhiteSpace(t.Name)).Select(t => t.Name).ToList();
        IReadOnlyList<string> Syn(Language l) => list.Where(t => t.Lang == l).SelectMany(t => t.Synonyms).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return new ProductNames(Primary(Language.Bg), Syn(Language.Bg), Primary(Language.En), Syn(Language.En), Primary(Language.Fi), Syn(Language.Fi));
    }

    private static string DisplayName(IEnumerable<(Language Lang, string Name)> translations)
    {
        var list = translations.Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToList();
        return (list.FirstOrDefault(t => t.Lang == Language.Bg).Name ?? list.FirstOrDefault(t => t.Lang == Language.En).Name ?? list.FirstOrDefault().Name ?? "?").Trim();
    }

    private static string Cut(string? text, int max)
    {
        var t = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return t.Length <= max ? t : t[..max].TrimEnd();
    }

    private Pending BuildPending(
        NutritionFoodIndex index, Guid productId, ProductCategory category, IEnumerable<(Language Lang, string Name, IReadOnlyList<string> Synonyms)> translations, List<FoodCandidate> ranked)
    {
        var list = translations.ToList();
        string? Name(Language l) => list.FirstOrDefault(t => t.Lang == l && !string.IsNullOrWhiteSpace(t.Name)).Name;
        var bg = Name(Language.Bg) ?? Name(Language.En) ?? Name(Language.Fi) ?? "?";
        var synonyms = list.SelectMany(t => t.Synonyms).Select(s => Cut(s, ProductNutritionLimits.MaxNameLength)).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).Take(ProductNutritionLimits.MaxSynonyms).ToList();
        var refs = new List<MatchCandidateRef>();
        var candidates = new List<NutritionCandidate>();
        foreach (var c in ranked.Take(ProductNutritionLimits.MaxCandidates))
        {
            var food = index.Foods[c.FoodIndex];
            var key = "c" + (refs.Count + 1).ToString(CultureInfo.InvariantCulture);
            refs.Add(new MatchCandidateRef(key, food.Id, c.BaseScore));
            var display = food.Source == "ncpha"
                ? $"{food.EnName ?? food.BgName} / {food.BgName}"
                : food.EnName ?? food.FiName ?? food.BgName ?? food.SourceFoodId;
            candidates.Add(new NutritionCandidate(key, Cut(display, ProductNutritionLimits.MaxNameLength), food.Source, StateLabel(food.State), food.IsDish, Cut(Summary(food), ProductNutritionLimits.MaxSummaryLength)));
        }

        var input = new ProductNutritionInput(
            productId.ToString("N", CultureInfo.InvariantCulture),
            Cut(bg, ProductNutritionLimits.MaxNameLength),
            Name(Language.En) is { } en ? Cut(en, ProductNutritionLimits.MaxNameLength) : null,
            Name(Language.Fi) is { } fi ? Cut(fi, ProductNutritionLimits.MaxNameLength) : null,
            synonyms,
            category.ToString(),
            candidates);
        return new Pending(productId, input, refs);
    }

    private static string StateLabel(FoodState s) => s switch
    {
        FoodState.Raw => "raw",
        FoodState.Cooked => "cooked",
        FoodState.Prepared => "processed",
        _ => "unknown",
    };

    private static string Summary(IndexedFood f)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(inv, $"{f.EnergyKcal:0} kcal");
        if (f.ProteinG is { } p) { sb.Append(inv, $"; P {p:0.#}"); }
        if (f.FatG is { } fa) { sb.Append(inv, $"; F {fa:0.#}"); }
        if (f.CarbohydrateG is { } c) { sb.Append(inv, $"; C {c:0.#}"); }
        sb.Append(" per 100 g");
        return sb.ToString();
    }

    private void WriteNoCandidateCsv(List<(Guid Id, string Name, int Lines)> rows)
    {
        Directory.CreateDirectory(StateDir(staging));
        var sb = new StringBuilder("ProductId,Lines,Name\n");
        foreach (var r in rows.OrderByDescending(r => r.Lines))
        {
            sb.Append(r.Id.ToString("N", CultureInfo.InvariantCulture)).Append(',').Append(r.Lines.ToString(CultureInfo.InvariantCulture)).Append(",\"").Append(r.Name.Replace("\"", "\"\"", StringComparison.Ordinal)).Append("\"\n");
        }

        File.WriteAllText(NoCandidatePath(staging), sb.ToString(), new UTF8Encoding(false));
    }

    private async Task FillCoverageAsync(FridgeForkDbContext db, Dictionary<Guid, int> usage, MatchSummary summary, CancellationToken ct)
    {
        var withFood = await db.ProductNutritionProfiles.AsNoTracking()
            .Where(p => p.FoodNutritionId != null && (p.MatchStatus == NutritionMatchStatus.Suggested || p.MatchStatus == NutritionMatchStatus.Confirmed))
            .Select(p => p.ProductId).ToListAsync(ct);
        summary.LinesWithFood = withFood.Sum(id => (long)usage.GetValueOrDefault(id));
    }

    // ---------------------------------------------------------------- batch

    private async Task SubmitAsync(FridgeForkDbContext db, List<Pending> pending, MatchSummary summary, CancellationToken ct)
    {
        var inputs = pending.Select(p => p.Input).ToList();
        var ticket = await matcher!.SubmitAsync(new ProductNutritionBatchRequest(inputs), ct);
        foreach (var rejected in ticket.Rejected)
        {
            summary.Fail(rejected.Reason.ToString());
        }

        if (ticket.BatchId is null)
        {
            return;
        }

        var state = new NutritionMatchBatchState(ticket.BatchId, inputs, pending.ToDictionary(p => p.Input.Key, p => p.Candidates, StringComparer.Ordinal), DateTimeOffset.UtcNow);
        SaveState(state);
        await log.WriteLineAsync($"Submitted batch {ticket.BatchId} ({inputs.Count:N0} products, {ticket.RequestCount:N0} requests).");
        await ResolveAsync(db, state, summary, dryRun: false, ct);
    }

    private async Task ResolveAsync(FridgeForkDbContext db, NutritionMatchBatchState state, MatchSummary summary, bool dryRun, CancellationToken ct)
    {
        var poll = await matcher!.PollAsync(state.BatchId, new ProductNutritionBatchRequest(state.Inputs), ct);
        switch (poll.Status.State)
        {
            case AiBatchState.Pending:
                summary.Pending = state.Inputs.Count;
                await log.WriteLineAsync($"Batch {state.BatchId} is still pending ({poll.Status.Completed}/{poll.Status.Total}). Re-run later.");
                return;
            case AiBatchState.Completed when poll.Result is { } result:
                summary.ForAi = Math.Max(summary.ForAi, state.Inputs.Count);
                await ApplyAsync(db, result, state.Candidates, summary, ct);
                await TryDeleteAsync(state.BatchId, ct);
                ClearState();
                return;
            default:
                await log.WriteLineAsync($"Batch {state.BatchId} ended {poll.Status.State}; dropped. Run again to resubmit.");
                await TryDeleteAsync(state.BatchId, ct);
                ClearState();
                summary.Fail("Batch" + poll.Status.State);
                return;
        }
    }

    // ---------------------------------------------------------------- apply

    private static async Task ApplyAsync(
        FridgeForkDbContext db, AiBatchResult<ProductNutritionPick> result, Dictionary<string, List<MatchCandidateRef>> candidates, MatchSummary summary, CancellationToken ct)
    {
        foreach (var f in result.Failures)
        {
            summary.Fail(f.Reason.ToString());
        }

        var ids = result.Items.Select(d => Guid.ParseExact(d.Key, "N")).Distinct().ToList();
        var profiles = await db.ProductNutritionProfiles.Where(p => ids.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
        var now = DateTime.UtcNow;
        foreach (var pick in result.Items)
        {
            var id = Guid.ParseExact(pick.Key, "N");
            profiles.TryGetValue(id, out var existing);
            if (IsProtected(existing))
            {
                continue;
            }

            var row = GetOrAdd(db, profiles, id, now);
            if (pick.CandidateKey is null)
            {
                Suggest(row, null, NutritionMatchMethod.Ai, null, pick.Confidence, pick.Reason, now);
                summary.AiNone++;
                continue;
            }

            var chosen = candidates.GetValueOrDefault(pick.Key)?.FirstOrDefault(c => c.Key == pick.CandidateKey);
            if (chosen is null)
            {
                summary.Fail("UnknownCandidate");
                continue;
            }

            Suggest(row, chosen.FoodId, NutritionMatchMethod.Ai, chosen.Score, pick.Confidence, pick.Reason, now);
            summary.AiPicked++;
            if (pick.Confidence == ProductNutritionVocabulary.Low)
            {
                summary.AiLow++;
            }
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    // ---------------------------------------------------------------- state

    private NutritionMatchBatchState? LoadState()
    {
        if (!File.Exists(StatePath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<NutritionMatchBatchState>(File.ReadAllText(StatePath, Encoding.UTF8), StagingJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveState(NutritionMatchBatchState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, StagingJson.Options), new UTF8Encoding(false));
        File.Move(temp, StatePath, overwrite: true);
    }

    private void ClearState()
    {
        if (File.Exists(StatePath))
        {
            File.Delete(StatePath);
        }
    }

    private async Task TryDeleteAsync(string batchId, CancellationToken ct)
    {
        try
        {
            await matcher!.DeleteBatchAsync(batchId, ct);
        }
        catch (AiClientException ex)
        {
            await log.WriteLineAsync($"Could not delete batch {batchId} at the provider: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- report

    public static void Print(MatchSummary s, MatchOptions o, TextWriter w)
    {
        var inv = CultureInfo.InvariantCulture;
        w.WriteLine(string.Create(inv, $"match-nutrition: selected {s.Selected:N0} products (top {o.Top}); skipped {s.SkippedProtected:N0} Confirmed/Admin and {s.SkippedHandled:N0} already handled."));
        w.WriteLine(string.Create(inv, $"  by method: Exact {s.Exact:N0}, Synonym {s.Synonym:N0}, Ai {s.AiPicked:N0} picked (low confidence {s.AiLow:N0}) + {s.AiNone:N0} NoMatch; left for the AI {s.ForAi:N0}; no candidate {s.NoCandidate:N0}; failed {s.Failed:N0}; pending {s.Pending:N0}{(s.Stopped ? "; STOPPED (budget)" : string.Empty)}."));
        foreach (var (reason, n) in s.Failures.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteLine($"  failure {reason}: {n:N0}");
        }

        if (s.LinesTotal > 0)
        {
            w.WriteLine(string.Create(inv, $"  recipe lines: top {o.Top} products cover {100.0 * s.LinesInSelection / s.LinesTotal:0.0} % of {s.LinesTotal:N0} lines; lines whose product has a Suggested or Confirmed food: {100.0 * s.LinesWithFood / s.LinesTotal:0.0} %."));
        }

        if (s.NoCandidateTop.Count > 0)
        {
            w.WriteLine("  top products with no candidate (by lines): " + string.Join("; ", s.NoCandidateTop.Take(10).Select(x => $"{x.Name} ({x.Lines})")));
        }

        if (o.Ai && !o.DryRun)
        {
            w.WriteLine($"  AI: {s.CallsEstimate:N0} calls of up to {ProductNutritionLimits.ChunkSize} products were needed for the {s.ForAi:N0} products.");
        }
    }
}
