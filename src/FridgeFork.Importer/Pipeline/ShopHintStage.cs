using System.Globalization;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.ShopHints;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The open shop-hint batch, persisted so a later run can poll it with the identical request.</summary>
internal sealed record ShopHintBatchState(string BatchId, List<string> Keys, List<string> Targets, int Attempt, DateTimeOffset SubmittedAt, bool OnlyMissing);

/// <summary>Counts of one draft-shop-hints run.</summary>
internal sealed class ShopHintSummary
{
    public int Submitted;
    public int Pending;
    public int DraftedTerms;
    public int DraftedPacks;
    public int SkippedReviewed;
    public int SkippedExisting;
    public int MissingTranslation;
    public int Resubmitted;
    public Dictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);

    public void Fail(string reason, int n = 1) => Failures[reason] = Failures.GetValueOrDefault(reason) + n;
}

/// <summary>
/// Smart Shopping Basket offline AI: drafts shop search terms and typical packs. Writes Draft only and never over Reviewed.
/// Each run polls the open batch first (same request, same order); a fresh batch is submitted only when none was open.
/// State: shop-hints-batch.json under the staging folder. Done batches are deleted at the provider after storing.
/// </summary>
internal sealed class ShopHintStage(Staging staging, IShopHintDrafter drafter, TextWriter log)
{
    private const int MaxAttempts = 3;

    private string StatePath => Path.Combine(staging.Root, "shop-hints-batch.json");

    public static string StateFile(Staging staging) => Path.Combine(staging.Root, "shop-hints-batch.json");

    public async Task<ShopHintSummary> RunAsync(FridgeForkDbContext db, IReadOnlyList<TranslationLanguage> targets, int top, bool onlyMissing, CancellationToken ct)
    {
        var summary = new ShopHintSummary();
        var state = LoadState();
        if (state is not null)
        {
            await log.WriteLineAsync($"Open shop-hint batch {state.BatchId} ({state.Keys.Count:N0} products, attempt {state.Attempt}).");
            await ResolveAsync(db, state, summary, ct);
            return summary;
        }

        var keys = await SelectAsync(db, targets, top, onlyMissing, ct);
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Shop hints: {keys.Count:N0} products selected (top {top}{(onlyMissing ? ", only missing" : string.Empty)}) for {string.Join(", ", targets)}."));
        if (keys.Count == 0)
        {
            return summary;
        }

        var fresh = await SubmitAsync(db, keys, targets, 1, onlyMissing, summary, ct);
        if (fresh is not null)
        {
            await ResolveAsync(db, fresh, summary, ct);
        }

        return summary;
    }

    // ---------------------------------------------------------------- select

    private static async Task<List<string>> SelectAsync(FridgeForkDbContext db, IReadOnlyList<TranslationLanguage> targets, int top, bool onlyMissing, CancellationToken ct)
    {
        var listCounts = await db.ShoppingListItems.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var recipeCounts = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var products = await db.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatus.Active)
            .Select(p => new
            {
                p.Id,
                Terms = p.Translations.Where(t => t.ShopSearchTerm != null).Select(t => t.Lang).ToList(),
                HasName = p.Translations.Any(t => t.Name != ""),
            })
            .ToListAsync(ct);
        var langs = targets.Select(LanguageMap.ToDomain).ToList();
        return products
            .Where(p => p.HasName && (!onlyMissing || langs.Any(l => !p.Terms.Contains(l))))
            .OrderByDescending(p => listCounts.GetValueOrDefault(p.Id))
            .ThenByDescending(p => recipeCounts.GetValueOrDefault(p.Id))
            .ThenBy(p => p.Id)
            .Take(Math.Min(top, ShopHintLimits.MaxProductsPerBatch))
            .Select(p => Key(p.Id))
            .ToList();
    }

    private static string Key(Guid id) => id.ToString("N", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- submit / poll

    private async Task<ShopHintBatchState?> SubmitAsync(FridgeForkDbContext db, List<string> keys, IReadOnlyList<TranslationLanguage> targets, int attempt, bool onlyMissing, ShopHintSummary summary, CancellationToken ct)
    {
        var request = await BuildRequestAsync(db, keys, targets, ct);
        if (request.Products.Count == 0)
        {
            return null;
        }

        var ticket = await drafter.SubmitAsync(request, ct);
        foreach (var rejected in ticket.Rejected)
        {
            summary.Fail(rejected.Reason.ToString());
        }

        if (ticket.BatchId is null)
        {
            return null;
        }

        summary.Submitted += request.Products.Count;
        var state = new ShopHintBatchState(ticket.BatchId, request.Products.Select(p => p.Key).ToList(), targets.Select(t => t.ToString()).ToList(), attempt, DateTimeOffset.UtcNow, onlyMissing);
        SaveState(state);
        await log.WriteLineAsync($"Submitted batch {ticket.BatchId} ({request.Products.Count:N0} products).");
        return state;
    }

    private async Task ResolveAsync(FridgeForkDbContext db, ShopHintBatchState state, ShopHintSummary summary, CancellationToken ct)
    {
        var targets = state.Targets.Select(Enum.Parse<TranslationLanguage>).ToList();
        var request = await BuildRequestAsync(db, state.Keys, targets, ct);
        if (request.Products.Count != state.Keys.Count)
        {
            await log.WriteLineAsync("The product list changed since submit; dropping the open batch (run again to resubmit).");
            await TryDeleteAsync(state.BatchId, ct);
            ClearState();
            return;
        }

        var poll = await drafter.PollAsync(state.BatchId, request, ct);
        switch (poll.Status.State)
        {
            case AiBatchState.Pending:
                summary.Pending = state.Keys.Count;
                await log.WriteLineAsync($"Batch {state.BatchId} is still pending ({poll.Status.Completed}/{poll.Status.Total}). Re-run later.");
                return;
            case AiBatchState.Completed when poll.Result is { } result:
                await StoreAsync(db, state, result, summary, ct);
                return;
            default:
                await log.WriteLineAsync($"Batch {state.BatchId} ended {poll.Status.State}; resubmitting.");
                ClearState();
                summary.Resubmitted++;
                var again = await SubmitAsync(db, state.Keys, targets, state.Attempt, state.OnlyMissing, summary, ct);
                if (again is not null)
                {
                    var poll2 = await drafter.PollAsync(again.BatchId, await BuildRequestAsync(db, again.Keys, targets, ct), ct);
                    if (poll2.Status.State == AiBatchState.Completed && poll2.Result is { } r2)
                    {
                        await StoreAsync(db, again, r2, summary, ct);
                    }
                    else
                    {
                        summary.Pending = again.Keys.Count;
                    }
                }

                return;
        }
    }

    private async Task StoreAsync(FridgeForkDbContext db, ShopHintBatchState state, AiBatchResult<ShopHint> result, ShopHintSummary summary, CancellationToken ct)
    {
        await ApplyAsync(db, result.Items, state.OnlyMissing, summary, ct);
        await TryDeleteAsync(state.BatchId, ct);
        ClearState();

        foreach (var f in result.Failures.Where(f => f.Reason != AiFailureReason.InputRejected))
        {
            // InputRejected is already counted once from ticket.Rejected at submit.
            summary.Fail(f.Reason.ToString());
        }

        var retry = result.Failures.Where(f => f.Reason != AiFailureReason.InputRejected).ToList();
        if (retry.Count > 0 && state.Attempt < MaxAttempts)
        {
            var retryKeys = retry.Select(f => f.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var retryTargets = retry.Select(f => f.Language).Where(l => l is not null).Select(l => l!.Value).Distinct().ToList();
            if (retryTargets.Count == 0)
            {
                retryTargets = state.Targets.Select(Enum.Parse<TranslationLanguage>).ToList();
            }

            await log.WriteLineAsync($"Retrying {retryKeys.Count:N0} failed products (attempt {state.Attempt + 1}).");
            await SubmitAsync(db, retryKeys, retryTargets, state.Attempt + 1, state.OnlyMissing, summary, ct);
        }
    }

    // ---------------------------------------------------------------- DB

    private static async Task<ShopHintBatchRequest> BuildRequestAsync(FridgeForkDbContext db, IReadOnlyList<string> keys, IReadOnlyList<TranslationLanguage> targets, CancellationToken ct)
    {
        var ids = keys.Select(k => Guid.ParseExact(k, "N")).ToList();
        var rows = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Category, p.IsPantryStaple, Translations = p.Translations.Select(t => new { t.Lang, t.Name, t.Synonyms }).ToList() })
            .ToListAsync(ct);
        var byKey = rows.ToDictionary(r => Key(r.Id), StringComparer.Ordinal);
        var inputs = new List<ShopHintProductInput>();
        foreach (var key in keys)
        {
            if (!byKey.TryGetValue(key, out var p))
            {
                continue;
            }

            ShopHintNames? Names(Language lang) => p.Translations.FirstOrDefault(t => t.Lang == lang && !string.IsNullOrWhiteSpace(t.Name)) is { } t
                ? new ShopHintNames(t.Name, t.Synonyms ?? [])
                : null;
            var category = p.Category == ProductCategory.Unclassified ? ClassificationVocabulary.ProductCategory.Pantry : p.Category.ToString();
            inputs.Add(new ShopHintProductInput(key, category, p.IsPantryStaple, Names(Language.Bg), Names(Language.En), Names(Language.Fi)));
        }

        return new ShopHintBatchRequest(inputs, targets);
    }

    private static async Task ApplyAsync(FridgeForkDbContext db, IReadOnlyList<ShopHint> hints, bool onlyMissing, ShopHintSummary summary, CancellationToken ct)
    {
        var ids = hints.Select(h => Guid.ParseExact(h.Key, "N")).Distinct().ToList();
        var products = await db.Products.Include(p => p.Translations).Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => Key(p.Id), StringComparer.Ordinal, ct);
        var packSetThisRun = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hint in hints)
        {
            if (!products.TryGetValue(hint.Key, out var product))
            {
                continue;
            }

            var row = product.Translations.FirstOrDefault(t => t.Lang == LanguageMap.ToDomain(hint.Language));
            if (row is null)
            {
                summary.MissingTranslation++;
            }
            else if (row.ShopSearchTermStatus == ShopHintStatus.Reviewed)
            {
                summary.SkippedReviewed++;
            }
            else if (onlyMissing && !string.IsNullOrWhiteSpace(row.ShopSearchTerm))
            {
                summary.SkippedExisting++;
            }
            else
            {
                row.ShopSearchTerm = hint.ShopSearchTerm;
                row.ShopSearchTermStatus = ShopHintStatus.Draft;
                summary.DraftedTerms++;
            }

            if (hint.TypicalPack is { } pack && !packSetThisRun.Contains(hint.Key))
            {
                if (product.TypicalPackStatus == ShopHintStatus.Reviewed)
                {
                    summary.SkippedReviewed++;
                }
                else if (!(onlyMissing && product.TypicalPack is not null))
                {
                    product.TypicalPack = new Quantity(pack.Amount, null, pack.Unit);
                    product.TypicalPackStatus = ShopHintStatus.Draft;
                    packSetThisRun.Add(hint.Key);
                    summary.DraftedPacks++;
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- state

    private ShopHintBatchState? LoadState()
    {
        if (!File.Exists(StatePath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ShopHintBatchState>(File.ReadAllText(StatePath, Encoding.UTF8), StagingJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveState(ShopHintBatchState state)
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

    public static void Print(ShopHintSummary s, TextWriter w)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Shop hints: submitted {s.Submitted:N0}, pending {s.Pending:N0}, drafted terms {s.DraftedTerms:N0}, drafted packs {s.DraftedPacks:N0}, skipped reviewed {s.SkippedReviewed:N0}, skipped existing {s.SkippedExisting:N0}, missing translation row {s.MissingTranslation:N0}, resubmitted {s.Resubmitted:N0}."));
        foreach (var (reason, n) in s.Failures.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteLine($"  failure {reason}: {n:N0}");
        }
    }
}
