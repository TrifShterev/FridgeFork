using System.Globalization;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The open allergen batch, persisted so a later run can poll it with the identical request.</summary>
internal sealed record AllergenBatchState(string BatchId, List<string> Keys, DateTimeOffset SubmittedAt);

/// <summary>Counts of one draft-allergens run.</summary>
internal sealed class AllergenSummary
{
    public int Selected;
    public int Drafted;
    public int LowConfidence;
    public int SkippedConfirmed;
    public int Pending;
    public bool Stopped;
    public string? StopReason;
    public Dictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);

    public int Failed => Failures.Values.Sum();

    public void Fail(string reason, int n = 1) => Failures[reason] = Failures.GetValueOrDefault(reason) + n;
}

/// <summary>
/// Allergen labelling offline AI: drafts the EU Annex II allergens of the most used catalogue products. Writes Suggested only
/// (never over Confirmed) together with the AI's confidence and reason for the reviewer. Sync path by default, provider batch
/// with <c>--batch</c> (state: allergens-batch.json under the staging folder; the next run polls it with the identical request).
/// </summary>
internal sealed class AllergenStage(Staging staging, IProductAllergenDrafter drafter, TextWriter log)
{
    public const int PageSize = 200;

    private string StatePath => Path.Combine(staging.Root, "allergens-batch.json");

    public async Task<AllergenSummary> RunAsync(FridgeForkDbContext db, int top, bool onlyMissing, bool batch, CancellationToken ct)
    {
        var summary = new AllergenSummary();
        try
        {
            if (batch && LoadState() is { } open)
            {
                await log.WriteLineAsync($"Open allergen batch {open.BatchId} ({open.Keys.Count:N0} products).");
                await ResolveAsync(db, open, summary, ct);
                return summary;
            }

            if (batch)
            {
                top = Math.Min(top, ProductAllergenLimits.MaxProductsPerBatch);
            }

            var (keys, skippedConfirmed) = await SelectAsync(db, top, onlyMissing, ct);
            summary.SkippedConfirmed += skippedConfirmed;
            summary.Selected = keys.Count;
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"Allergens: {keys.Count:N0} products selected (top {top}{(onlyMissing ? ", only missing" : string.Empty)}, {(batch ? "batch" : "sync")})."));
            if (keys.Count == 0)
            {
                return summary;
            }

            if (batch)
            {
                await SubmitAsync(db, keys, summary, ct);
            }
            else
            {
                foreach (var page in keys.Chunk(PageSize))
                {
                    var request = await BuildInputsAsync(db, page, ct);
                    var result = await drafter.DraftAsync(request, ct);
                    await ApplyAsync(db, result, summary, ct);
                    await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  stored page: drafted {summary.Drafted:N0} so far."));
                }
            }
        }
        catch (AiBudgetExceededException ex)
        {
            summary.Stopped = true;
            summary.StopReason = ex.Message;
            await log.WriteLineAsync($"AI budget exceeded; stopping. Re-run to resume: {ex.Message}");
        }

        return summary;
    }

    // ---------------------------------------------------------------- select

    private static async Task<(List<string> Keys, int SkippedConfirmed)> SelectAsync(FridgeForkDbContext db, int top, bool onlyMissing, CancellationToken ct)
    {
        var counts = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var products = await db.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatus.Active && p.Translations.Any(t => t.Name != ""))
            .Select(p => new { p.Id, p.AllergenStatus })
            .ToListAsync(ct);
        var ranked = products
            .OrderByDescending(p => counts.GetValueOrDefault(p.Id))
            .ThenBy(p => p.Id)
            .ToList();
        var skipped = ranked.Take(top).Count(p => p.AllergenStatus == ClassificationStatus.Confirmed);
        var keys = ranked
            .Where(p => p.AllergenStatus != ClassificationStatus.Confirmed && (!onlyMissing || p.AllergenStatus == ClassificationStatus.Unclassified))
            .Take(top)
            .Select(p => Key(p.Id))
            .ToList();
        return (keys, skipped);
    }

    private static string Key(Guid id) => id.ToString("N", CultureInfo.InvariantCulture);

    private static async Task<List<ProductAllergenInput>> BuildInputsAsync(FridgeForkDbContext db, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var ids = keys.Select(k => Guid.ParseExact(k, "N")).ToList();
        var rows = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, Translations = p.Translations.Select(t => new { t.Lang, t.Name }).ToList() })
            .ToListAsync(ct);
        var byKey = rows.ToDictionary(r => Key(r.Id), StringComparer.Ordinal);
        var inputs = new List<ProductAllergenInput>();
        foreach (var key in keys)
        {
            if (!byKey.TryGetValue(key, out var p))
            {
                continue;
            }

            var bg = p.Translations.FirstOrDefault(t => t.Lang == Language.Bg && !string.IsNullOrWhiteSpace(t.Name))?.Name;
            var en = p.Translations.FirstOrDefault(t => t.Lang == Language.En && !string.IsNullOrWhiteSpace(t.Name))?.Name;
            var name = bg ?? en ?? p.Translations.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name))?.Name;
            if (name is null)
            {
                continue;
            }

            inputs.Add(new ProductAllergenInput(key, name, en));
        }

        return inputs;
    }

    // ---------------------------------------------------------------- batch

    private async Task SubmitAsync(FridgeForkDbContext db, List<string> keys, AllergenSummary summary, CancellationToken ct)
    {
        var inputs = await BuildInputsAsync(db, keys, ct);
        if (inputs.Count == 0)
        {
            return;
        }

        var ticket = await drafter.SubmitAsync(new ProductAllergenBatchRequest(inputs), ct);
        foreach (var rejected in ticket.Rejected)
        {
            summary.Fail(rejected.Reason.ToString());
        }

        if (ticket.BatchId is null)
        {
            return;
        }

        var state = new AllergenBatchState(ticket.BatchId, inputs.Select(i => i.Key).ToList(), DateTimeOffset.UtcNow);
        SaveState(state);
        await log.WriteLineAsync($"Submitted batch {ticket.BatchId} ({inputs.Count:N0} products).");
        await ResolveAsync(db, state, summary, ct);
    }

    private async Task ResolveAsync(FridgeForkDbContext db, AllergenBatchState state, AllergenSummary summary, CancellationToken ct)
    {
        var inputs = await BuildInputsAsync(db, state.Keys, ct);
        if (inputs.Count != state.Keys.Count)
        {
            await log.WriteLineAsync("The product list changed since submit; dropping the open batch (run again to resubmit).");
            await TryDeleteAsync(state.BatchId, ct);
            ClearState();
            return;
        }

        var poll = await drafter.PollAsync(state.BatchId, new ProductAllergenBatchRequest(inputs), ct);
        switch (poll.Status.State)
        {
            case AiBatchState.Pending:
                summary.Pending = state.Keys.Count;
                await log.WriteLineAsync($"Batch {state.BatchId} is still pending ({poll.Status.Completed}/{poll.Status.Total}). Re-run later.");
                return;
            case AiBatchState.Completed when poll.Result is { } result:
                summary.Selected = Math.Max(summary.Selected, state.Keys.Count);
                await ApplyAsync(db, result, summary, ct);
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

    private static async Task ApplyAsync(FridgeForkDbContext db, AiBatchResult<ProductAllergenDraft> result, AllergenSummary summary, CancellationToken ct)
    {
        foreach (var f in result.Failures)
        {
            summary.Fail(f.Reason.ToString());
        }

        var ids = result.Items.Select(d => Guid.ParseExact(d.Key, "N")).Distinct().ToList();
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => Key(p.Id), StringComparer.Ordinal, ct);
        foreach (var draft in result.Items)
        {
            if (!products.TryGetValue(draft.Key, out var product))
            {
                continue;
            }

            var flags = Allergen.None;
            var valid = true;
            foreach (var code in draft.Allergens)
            {
                if (ClassificationVocabulary.AllergenCode.TryParse(code, out var flag))
                {
                    flags |= flag;
                }
                else
                {
                    valid = false;
                }
            }

            flags = AllergenRules.Normalize(flags);
            if (!valid || !AllergenRules.IsValid(flags))
            {
                summary.Fail("InvalidCodes");
                continue;
            }

            if (!product.SuggestAllergens(flags, draft.Confidence, draft.Reason))
            {
                summary.SkippedConfirmed++;
                continue;
            }

            summary.Drafted++;
            if (draft.Confidence == ProductAllergenVocabulary.Low)
            {
                summary.LowConfidence++;
            }
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    // ---------------------------------------------------------------- state

    private AllergenBatchState? LoadState()
    {
        if (!File.Exists(StatePath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AllergenBatchState>(File.ReadAllText(StatePath, Encoding.UTF8), StagingJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveState(AllergenBatchState state)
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
            await drafter.DeleteBatchAsync(batchId, ct);
        }
        catch (AiClientException ex)
        {
            await log.WriteLineAsync($"Could not delete batch {batchId} at the provider: {ex.Message}");
        }
    }

    public static void Print(AllergenSummary s, TextWriter w)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Allergens: selected {s.Selected:N0}, drafted {s.Drafted:N0} (low confidence {s.LowConfidence:N0}), failed {s.Failed:N0}, skipped confirmed {s.SkippedConfirmed:N0}, pending {s.Pending:N0}{(s.Stopped ? ", STOPPED (budget)" : string.Empty)}."));
        foreach (var (reason, n) in s.Failures.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteLine($"  failure {reason}: {n:N0}");
        }

        if (s.Failed > 0)
        {
            w.WriteLine("Failed products stay as they were: re-run with --only-missing to retry them.");
        }
    }
}
