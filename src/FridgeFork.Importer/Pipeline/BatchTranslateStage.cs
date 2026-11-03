using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

/// <summary>
/// The resumable bulk-translate flow over the provider's batch API. Each run:
/// 1. polls every open batch (re-loading the source texts by the stored keys, in the stored order): pending stays,
///    completed is stored as drafts and then deleted at the provider, failed/expired/cancelled is cleared;
/// 2. submits the untranslated rest in batches within the limits (a 413/429 shrinks the batch or waits);
/// 3. polls once more (a fast provider, or the Fake, finishes at once) and prints a status.
/// It exits cleanly while batches are pending, so it can be re-run later. State: translate-batches.json in the staging folder.
/// </summary>
internal sealed class BatchTranslateStage(Staging staging, IBatchTranslationService batches, TextWriter log)
{
    /// <summary>Warn when a batch has been open this long; the provider keeps batch data for 30 days.</summary>
    private static readonly TimeSpan StaleWarning = TimeSpan.FromDays(20);

    /// <summary>The wait before retrying a smaller batch after HTTP 429.</summary>
    public static TimeSpan RateLimitWait { get; set; } = TimeSpan.FromSeconds(60);

    private static readonly TranslationLanguage[] Targets = [TranslationLanguage.En, TranslationLanguage.Fi];

    private readonly BatchStore _batchStore = staging.Batches();
    private FailureStore _failures = staging.Failures();
    private Dictionary<string, MappedRecipe> _recipeByKey = new(StringComparer.Ordinal);
    private Dictionary<string, ProductTranslationSource> _productByKey = new(StringComparer.Ordinal);
    private Dictionary<string, string> _hashByKey = new(StringComparer.Ordinal);
    private bool _stopped;
    private int _storedRecipes;
    private int _storedProducts;
    private int _completedBatches;
    private int _clearedBatches;
    private int _submittedBatches;
    private int _retryLater;

    public async Task<int> RunAsync(MappedCatalogue catalogue, SelectionFile selection, int? limit, bool resetFailures, CancellationToken ct)
    {
        if (resetFailures)
        {
            var reset = _failures.ResetRetryable(StageNames.TranslateRecipes) + _failures.ResetRetryable(StageNames.TranslateProducts);
            _failures.Save();
            await log.WriteLineAsync($"Reset {reset} retryable failures.");
        }

        var selected = AiStages.SelectedRecipes(catalogue, selection);
        _recipeByKey = selected.ToDictionary(r => r.ExternalId, StringComparer.Ordinal);
        _hashByKey = selected.ToDictionary(r => r.ExternalId, r => r.SourceHash, StringComparer.Ordinal);
        var synonyms = catalogue.Products.ToDictionary(p => p.Key, p => p.SynonymsBg, StringComparer.Ordinal);
        _productByKey = selected
            .SelectMany(Pool.DistinctProductKeys)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(ProductKeys.For, n => new ProductTranslationSource(ProductKeys.For(n), n, synonyms.GetValueOrDefault(n) ?? []), StringComparer.Ordinal);

        var recipes = selected.Take(limit ?? int.MaxValue).ToList();
        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Batch translate: {recipes.Count:N0} selected recipes (original BG text) to EN and FI. Open batches: {_batchStore.All.Count}."));

        await PollOpenBatchesAsync(ct);
        if (!_stopped)
        {
            await SubmitRecipesAsync(recipes, ct);
        }

        if (!_stopped)
        {
            var productKeys = recipes.SelectMany(Pool.DistinctProductKeys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(ProductKeys.For).ToList();
            await SubmitProductsAsync(productKeys, ct);
        }

        if (!_stopped && _submittedBatches > 0)
        {
            await PollOpenBatchesAsync(ct);
        }

        _failures.Save();
        PrintSummary();
        return _stopped ? 1 : 0;
    }

    // ------------------------------------------------------------------ poll

    private async Task PollOpenBatchesAsync(CancellationToken ct)
    {
        foreach (var record in _batchStore.All.ToList())
        {
            if (_stopped)
            {
                return;
            }

            try
            {
                var age = DateTimeOffset.UtcNow - record.SubmittedAt;
                var languages = record.Languages.Select(LanguageMap.ToAi).ToList();
                if (record.Kind == BatchRecord.Recipes)
                {
                    var sources = record.Keys.Where(_recipeByKey.ContainsKey)
                        .Select(k => new RecipeTranslationSource(k, AiStages.TranslationText(_recipeByKey[k]))).ToList();
                    if (sources.Count == 0)
                    {
                        await ClearAsync(record, "none of its recipes is selected any more");
                        continue;
                    }

                    var poll = await batches.PollRecipesAsync(record.BatchId, new RecipeTranslationBatchRequest(sources, languages, TranslationLanguage.Bg), ct);
                    await HandleAsync(record, age, poll, StoreRecipes, ct);
                }
                else
                {
                    var sources = record.Keys.Where(_productByKey.ContainsKey).Select(k => _productByKey[k]).ToList();
                    if (sources.Count != record.Keys.Count)
                    {
                        // The product list must equal the submitted one, or the chunk fingerprints no longer match.
                        await ClearAsync(record, "its product list changed since submit");
                        continue;
                    }

                    var poll = await batches.PollProductsAsync(record.BatchId, new ProductTranslationBatchRequest(sources, languages, TranslationLanguage.Bg), ct);
                    await HandleAsync(record, age, poll, StoreProducts, ct);
                }
            }
            catch (AiClientException ex)
            {
                _stopped = true;
                await log.WriteLineAsync($"  Poll stopped ({ex.Message}). Open batches are kept; run translate again later.");
            }
        }
    }

    private async Task HandleAsync<T>(
        BatchRecord record,
        TimeSpan age,
        BatchTranslationPoll<T> poll,
        Func<BatchRecord, AiBatchResult<T>, int> store,
        CancellationToken ct)
    {
        switch (poll.Status.State)
        {
            case AiBatchState.Pending:
                _batchStore.Upsert(record with { Status = "Pending" });
                _retryLater++;
                await log.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  {record.Kind} batch {record.BatchId}: pending ({poll.Status.Completed}/{poll.Status.Total} requests done, open {age.TotalHours:F1} h){(age > StaleWarning ? " WARNING: open for over 20 days, the provider keeps batch data for 30. Collect soon." : string.Empty)}"));
                break;

            case AiBatchState.Completed when poll.Result is { } result:
                var stored = store(record, result);
                _batchStore.Remove(record.BatchId);
                _completedBatches++;
                await log.WriteLineAsync($"  {record.Kind} batch {record.BatchId}: completed, {stored} drafts stored, {result.Failures.Count} failures kept for the next submit.");
                try
                {
                    await batches.DeleteBatchAsync(record.BatchId, ct);
                }
                catch (AiClientException ex)
                {
                    await log.WriteLineAsync($"    Could not delete the batch at the provider (it expires there on its own): {ex.Message}");
                }

                break;

            default:
                await ClearAsync(record, $"state {poll.Status.State}{(poll.Status.Error is { } e ? ": " + e : string.Empty)}");
                break;
        }
    }

    private async Task ClearAsync(BatchRecord record, string why)
    {
        _batchStore.Remove(record.BatchId);
        _clearedBatches++;
        await log.WriteLineAsync($"  {record.Kind} batch {record.BatchId}: cleared ({why}); its items are resubmitted.");
    }

    private int StoreRecipes(BatchRecord record, AiBatchResult<TranslatedRecipe> result)
    {
        var covered = record.Rows.ToHashSet();
        var items = result.Items
            .Where(t => _hashByKey.ContainsKey(t.Key) && covered.Contains((t.Key, t.Language.ToIsoCode())))
            .ToList();
        staging.RecipeTranslations.Append(items.Select(t => new TranslatedRecipeRecord(
            t.Key, t.Language.ToIsoCode(), t.Text.Title, t.Text.Description, [.. t.Text.IngredientNames], [.. t.Text.Steps], _hashByKey[t.Key])));
        Reconcile(StageNames.TranslateRecipes, covered, items.Select(t => (t.Key, t.Language.ToIsoCode())).ToHashSet(), result.Failures);
        _storedRecipes += items.Count;
        return items.Count;
    }

    private int StoreProducts(BatchRecord record, AiBatchResult<TranslatedProduct> result)
    {
        var covered = record.Rows.ToHashSet();
        var items = result.Items.Where(t => covered.Contains((t.Key, t.Language.ToIsoCode()))).ToList();
        staging.ProductTranslations.Append(items.Select(t => new TranslatedProductRecord(t.Key, t.Language.ToIsoCode(), t.Name, [.. t.Synonyms])));
        Reconcile(StageNames.TranslateProducts, covered, items.Select(t => (t.Key, t.Language.ToIsoCode())).ToHashSet(), result.Failures);
        _storedProducts += items.Count;
        return items.Count;
    }

    /// <summary>Clears the failure bookkeeping of stored rows and records one attempt for every other row (permanent for InputRejected).</summary>
    private void Reconcile(string stage, HashSet<(string Key, string Lang)> covered, HashSet<(string Key, string Lang)> ok, IReadOnlyList<AiItemFailure> failures)
    {
        var failureByRow = new Dictionary<(string, string), AiItemFailure>();
        foreach (var f in failures.Where(f => f.Language is not null))
        {
            failureByRow.TryAdd((f.Key, f.Language!.Value.ToIsoCode()), f);
        }

        foreach (var row in covered)
        {
            var unit = row.Key + "|" + row.Lang;
            if (ok.Contains(row))
            {
                _failures.Clear(stage, unit);
                continue;
            }

            var failure = failureByRow.GetValueOrDefault(row);
            _failures.RecordFailure(
                stage,
                unit,
                (failure?.Reason ?? AiFailureReason.MissingFromOutput).ToString(),
                failure?.Detail ?? "No result and no failure reported.",
                failure?.Reason == AiFailureReason.InputRejected);
        }

        _failures.Save();
    }

    // ------------------------------------------------------------------ submit

    private HashSet<(string Key, string Lang)> InFlight(string kind) =>
        _batchStore.All.Where(b => b.Kind == kind).SelectMany(b => b.Rows).ToHashSet();

    private async Task SubmitRecipesAsync(List<MappedRecipe> recipes, CancellationToken ct)
    {
        var existing = staging.RecipeTranslations.LoadAll();
        var inFlight = InFlight(BatchRecord.Recipes);
        var missing = new List<(string Key, string[] Langs)>();
        foreach (var recipe in recipes)
        {
            var langs = Targets.Select(t => t.ToIsoCode())
                .Where(iso => !(existing.TryGetValue(recipe.ExternalId + "|" + iso, out var d) && d.SourceHash == recipe.SourceHash))
                .Where(iso => !inFlight.Contains((recipe.ExternalId, iso)))
                .Where(iso => !_failures.IsExhausted(StageNames.TranslateRecipes, recipe.ExternalId + "|" + iso))
                .ToArray();
            if (langs.Length > 0)
            {
                missing.Add((recipe.ExternalId, langs));
            }
        }

        foreach (var group in missing.GroupBy(m => string.Join(',', m.Langs)))
        {
            var languages = group.First().Langs.ToList();
            await SubmitChunksAsync(
                BatchRecord.Recipes,
                group.Select(m => m.Key).ToList(),
                languages,
                BatchTranslationLimits.MaxRecipesPerBatch,
                StageNames.TranslateRecipes,
                (keys, targets) => batches.SubmitRecipesAsync(
                    new RecipeTranslationBatchRequest(keys.Select(k => new RecipeTranslationSource(k, AiStages.TranslationText(_recipeByKey[k]))).ToList(), targets, TranslationLanguage.Bg), ct),
                ct);
            if (_stopped)
            {
                return;
            }
        }
    }

    private async Task SubmitProductsAsync(List<string> productKeys, CancellationToken ct)
    {
        var existing = staging.ProductTranslations.LoadAll();
        var inFlight = InFlight(BatchRecord.Products);
        var missing = new List<(string Key, string[] Langs)>();
        foreach (var key in productKeys)
        {
            var langs = Targets.Select(t => t.ToIsoCode())
                .Where(iso => !existing.ContainsKey(key + "|" + iso))
                .Where(iso => !inFlight.Contains((key, iso)))
                .Where(iso => !_failures.IsExhausted(StageNames.TranslateProducts, key + "|" + iso))
                .ToArray();
            if (langs.Length > 0)
            {
                missing.Add((key, langs));
            }
        }

        foreach (var group in missing.GroupBy(m => string.Join(',', m.Langs)))
        {
            var languages = group.First().Langs.ToList();
            await SubmitChunksAsync(
                BatchRecord.Products,
                group.Select(m => m.Key).ToList(),
                languages,
                BatchTranslationLimits.MaxProductsPerBatch,
                StageNames.TranslateProducts,
                (keys, targets) => batches.SubmitProductsAsync(
                    new ProductTranslationBatchRequest(keys.Select(k => _productByKey[k]).ToList(), targets, TranslationLanguage.Bg), ct),
                ct);
            if (_stopped)
            {
                return;
            }
        }
    }

    private async Task SubmitChunksAsync(
        string kind,
        List<string> keys,
        List<string> languages,
        int maxSize,
        string stage,
        Func<IReadOnlyList<string>, IReadOnlyList<TranslationLanguage>, Task<BatchTranslationTicket>> submit,
        CancellationToken ct)
    {
        var targets = languages.Select(LanguageMap.ToAi).ToList();
        var position = 0;
        var size = maxSize;
        while (position < keys.Count && !_stopped)
        {
            var take = Math.Min(size, keys.Count - position);
            var chunk = keys.GetRange(position, take);
            BatchTranslationTicket ticket;
            try
            {
                ticket = await submit(chunk, targets);
            }
            catch (AiClientException ex) when (ex is not AiBudgetExceededException && ex.StatusCode is 413 or 429 && take > 1)
            {
                size = Math.Max(1, take / 2);
                await log.WriteLineAsync($"  {kind}: the provider answered {ex.StatusCode}; retrying with batches of {size}{(ex.StatusCode == 429 ? $" after {RateLimitWait.TotalSeconds:N0} s" : string.Empty)}.");
                if (ex.StatusCode == 429)
                {
                    await Task.Delay(RateLimitWait, ct);
                }

                continue;
            }
            catch (AiClientException ex)
            {
                _stopped = true;
                await log.WriteLineAsync($"  {kind}: submit stopped ({(ex is AiBudgetExceededException ? "request budget used up" : ex.Message)}). Stored results and open batches are kept; run translate again to resume.");
                return;
            }

            position += take;
            foreach (var rejected in ticket.Rejected.Where(r => r.Language is not null))
            {
                _failures.RecordFailure(stage, rejected.Key + "|" + rejected.Language!.Value.ToIsoCode(), nameof(AiFailureReason.InputRejected), rejected.Detail, permanent: true);
            }

            _failures.Save();

            if (ticket.BatchId is { } batchId)
            {
                _batchStore.Upsert(new BatchRecord(batchId, kind, DateTimeOffset.UtcNow, "Pending", chunk, languages));
                _submittedBatches++;
                await log.WriteLineAsync($"  {kind}: submitted batch {batchId} ({chunk.Count} items x {languages.Count} languages, {ticket.RequestCount} requests, {ticket.Rejected.Count} rejected).");
            }
            else
            {
                await log.WriteLineAsync($"  {kind}: nothing sent for {chunk.Count} items ({ticket.Rejected.Count} rejected as input).");
            }
        }
    }

    // ------------------------------------------------------------------ summary

    private void PrintSummary()
    {
        var open = _batchStore.All;
        var inv = CultureInfo.InvariantCulture;
        log.WriteLine(string.Create(inv, $"This run: {_submittedBatches} batches submitted, {_completedBatches} completed, {_clearedBatches} cleared (failed/expired/cancelled/stale); stored {_storedRecipes:N0} recipe drafts and {_storedProducts:N0} product drafts."));
        log.WriteLine(string.Create(inv, $"Open batches: {open.Count} ({open.Count(b => b.Kind == BatchRecord.Recipes)} recipes, {open.Count(b => b.Kind == BatchRecord.Products)} products)."));
        var retryable = _failures.All.Count(f => f.Stage is StageNames.TranslateRecipes or StageNames.TranslateProducts && !f.Permanent && f.Attempts < AiStageRunner.MaxAttempts);
        var permanent = _failures.All.Count(f => f.Stage is StageNames.TranslateRecipes or StageNames.TranslateProducts && (f.Permanent || f.Attempts >= AiStageRunner.MaxAttempts));
        log.WriteLine(string.Create(inv, $"Failures: {retryable:N0} will be resubmitted on the next run, {permanent:N0} are final (rejected or out of attempts)."));
        log.WriteLine(_stopped
            ? "STOPPED early on a provider error; re-run translate to resume."
            : open.Count > 0
                ? "Batches are still pending at the provider. Re-run 'translate' later to collect them (exit code 0)."
                : retryable > 0
                    ? "Run 'translate' again to resubmit the failed items."
                    : "Nothing left to translate or collect.");
    }
}
