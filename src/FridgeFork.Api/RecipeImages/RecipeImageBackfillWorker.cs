using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.RecipeImages;

/// <summary>
/// Finds a CC0 stock photo for every recipe without one and stores it through the image store. One cycle:
/// <list type="number">
/// <item>load the stock photo catalogue (retry 2 s doubling to 60 s until it works);</item>
/// <item>read a batch of recipes without a photo (<c>IRecipeImageQueue</c>, own scope), shortlist photos for each title in
/// memory and, when <c>RecipeImages:Search</c> is on, add the re-scored hits of each configured
/// <see cref="IPhotoSearchSource"/> (throttled or failing sources are paused; a recipe whose candidates depend on a paused
/// source is left undecided rather than NoMatch; each source's daily download cap is kept in
/// <see cref="PhotoSourceBudget"/>, counted here after every download attempt), then let the picker choose (one call per
/// batch; the model sees only the candidates);</item>
/// <item>per recipe, in its own scope, run <see cref="BackfillRecipeImageHandler"/> (download, re-encode, store, save), pausing
/// <see cref="RecipeImageOptions.ThrottleDelay"/> after each download; a download of a search source's photo that the image
/// host throttles (429, never retried) pauses that source for its Retry-After, leaves the recipe undecided (not marked) and
/// is not counted against the budget;</item>
/// <item>after a batch that stored photos, refresh those recipes in the catalogue index so cards show them;</item>
/// <item>stop when nothing is left (a read returns no recipe that is not already undecided in this run), then sleep
/// <see cref="RecipeImageOptions.IdleInterval"/>; or stop at <see cref="RecipeImageOptions.MaxRecipesPerRun"/> (work is
/// probably left), then sleep the shorter <see cref="RecipeImageOptions.RunCooldown"/>.</item>
/// </list>
/// A spent AI budget pauses until the next UTC day; an AI failure leaves the batch undecided and tries again after 15
/// minutes. It never crashes the host and returns cleanly on shutdown. Disabled (returns at once) unless
/// <c>RecipeImages:Enabled</c> is true. It injects singletons only; every database touch happens in its own scope, one at a
/// time, so no DbContext outlives a unit of work.
/// </summary>
internal sealed partial class RecipeImageBackfillWorker(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    PhotoCatalogCache catalogue,
    IOptions<RecipeImageOptions> options,
    TimeProvider timeProvider,
    ILogger<RecipeImageBackfillWorker> logger) : BackgroundService
{
    private static readonly TimeSpan FirstCatalogueDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxCatalogueDelay = TimeSpan.FromSeconds(60);

    /// <summary>The wait after a failure of the database or the AI provider, before the next cycle.</summary>
    internal static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan MidnightSlack = TimeSpan.FromMinutes(1);

    /// <summary>Hits asked from a search source per query, before re-scoring (Pixabay returns a page of 20).</summary>
    private const int SearchHitsPerQuery = 20;

    /// <summary>The core-dish query runs only when the full title kept fewer candidates than this.</summary>
    private const int CoreQueryBelow = 3;

    /// <summary>A throttle wait up to this long is waited out in place (once per query) instead of skipping the source.</summary>
    private static readonly TimeSpan MaxInlineThrottleWait = TimeSpan.FromSeconds(65);

    /// <summary>How long a search source that failed (not throttled) is left alone.</summary>
    private static readonly TimeSpan SourceFailurePause = TimeSpan.FromMinutes(5);

    /// <summary>The shortest sleep of a run that stopped because every search source is paused.</summary>
    private static readonly TimeSpan MinThrottledSleep = TimeSpan.FromMinutes(1);

    /// <summary>The search sources in use, in <c>RecipeImages:Search:Order</c>; empty when search is off or none is configured.</summary>
    private IReadOnlyList<IPhotoSearchSource> _sources = [];

    /// <summary>The daily download caps of the search sources (null when not registered: no cap).</summary>
    private PhotoSourceBudget? _budget;

    /// <summary>A search source is not asked before this time (throttled or failed). Survives runs; the worker is single-threaded.</summary>
    private readonly Dictionary<string, DateTimeOffset> _pausedUntil = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting first.
        await Task.Yield();

        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        if (!isService.IsService(typeof(IRecipeImageQueue)) || !isService.IsService(typeof(IRecipePhotoPicker)))
        {
            LogMissingPorts(logger);
            return;
        }

        ResolveSearchSources(settings);
        LogStarted(logger, settings.BatchSize, settings.MaxRecipesPerRun);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = await RunCycleAsync(settings, stoppingToken);
                LogSleeping(logger, wait.TotalMinutes);
                await Task.Delay(wait, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One run. Returns how long to sleep before the next one; throws only <see cref="OperationCanceledException"/>.</summary>
    private async Task<TimeSpan> RunCycleAsync(RecipeImageOptions settings, CancellationToken cancellationToken)
    {
        try
        {
            var index = await LoadCatalogueAsync(cancellationToken);
            return await ProcessAsync(settings, index, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // The worker must never stop the host; the failure is logged and the cycle repeated later.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCycleFailed(logger, ex, ErrorRetryDelay.TotalMinutes);
            return ErrorRetryDelay;
        }
    }

    /// <summary>Loads (or refreshes) the photo catalogue; retries with back-off until it works or the host stops.</summary>
    private async Task<PhotoCandidateIndex> LoadCatalogueAsync(CancellationToken cancellationToken)
    {
        var delay = FirstCatalogueDelay;
        var attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                return await catalogue.GetAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A failed catalogue load is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogCatalogueFailed(logger, ex, attempt, delay.TotalSeconds);
            }

            await Task.Delay(delay, timeProvider, cancellationToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxCatalogueDelay.Ticks));
        }
    }

    private async Task<TimeSpan> ProcessAsync(RecipeImageOptions settings, PhotoCandidateIndex photos, CancellationToken cancellationToken)
    {
        var handled = 0;
        var matched = 0;

        // Recipes left undecided this run (the picker skipped them, or a search source could not run): not asked again until
        // the next run.
        var undecided = new HashSet<Guid>();

        // Sources whose image host answered 429 to a download in this run: their later picks are not downloaded while the
        // source is paused (a pick from a source paused only for its search API is still downloaded, as before).
        var throttledDownloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (handled < settings.MaxRecipesPerRun)
        {
            var take = Math.Min(settings.BatchSize, settings.MaxRecipesPerRun - handled);
            var pending = await ReadPendingAsync(settings, take + undecided.Count, cancellationToken);
            var batch = pending.Where(p => !undecided.Contains(p.RecipeId)).Take(take).ToList();
            if (batch.Count == 0)
            {
                break;
            }

            var handledBefore = handled;

            // Candidates: the FoodiesFeed shortlist (in memory) plus the search sources' re-scored hits. A recipe with no
            // candidate after every source ran is a decision right away: NoMatch. With no candidate but a source that could
            // not run (throttled or failed), it stays undecided, so it is retried later instead of burned.
            var withCandidates = new List<(PendingRecipeImage Recipe, IReadOnlyList<ScoredPhoto> Candidates)>();
            var found = new Dictionary<Guid, GatheredCandidates>();
            var matchedIds = new List<Guid>();
            foreach (var recipe in batch)
            {
                var gathered = await GatherCandidatesAsync(recipe, photos, settings, cancellationToken);
                if (gathered.Candidates.Count == 0)
                {
                    if (gathered.Incomplete)
                    {
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    await HandleAsync(new BackfillRecipeImageCommand(recipe.RecipeId, null), cancellationToken);
                    handled++;
                }
                else
                {
                    withCandidates.Add((recipe, gathered.Candidates));
                    found[recipe.RecipeId] = gathered;
                }
            }

            if (withCandidates.Count > 0)
            {
                IReadOnlyDictionary<string, string?> picks;
                try
                {
                    picks = await PickAsync(withCandidates, cancellationToken);
                }
                catch (AiBudgetExceededException)
                {
                    var pause = UntilNextUtcDay();
                    LogBudgetExceeded(logger, pause.TotalHours);
                    await RefreshIndexAsync(matchedIds, cancellationToken);
                    return pause;
                }
                catch (AiClientException ex)
                {
                    LogPickerFailed(logger, ex, ErrorRetryDelay.TotalMinutes);
                    await RefreshIndexAsync(matchedIds, cancellationToken);
                    return ErrorRetryDelay;
                }

                foreach (var (recipe, candidates) in withCandidates)
                {
                    var key = RecipeRef(recipe.RecipeId);
                    if (!picks.TryGetValue(key, out var slug))
                    {
                        // Undecided: stays NotSearched and is tried again in a later run.
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    var photo = slug is null ? null : candidates.Select(c => c.Photo).FirstOrDefault(p => p.Slug == slug);
                    if (slug is not null && photo is null)
                    {
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    var gathered = found[recipe.RecipeId];
                    if (photo is null && gathered.Incomplete)
                    {
                        // "None fits" while a source could not run is not final: retry later rather than NoMatch.
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    var source = photo is null
                        ? null
                        : gathered.SourceBySlug.GetValueOrDefault(photo.Slug) ?? PhotoSearchSourceNames.OfSlug(photo.Slug);
                    if (source is not null && _budget is not null && !_budget.HasDownloadsLeft(source))
                    {
                        // The source's daily download cap is reached: the recipe waits for another day.
                        var untilReset = _budget.UntilReset();
                        Pause(source, untilReset);
                        LogDownloadCapReached(logger, source, untilReset.TotalHours);
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    if (source is not null && throttledDownloads.Contains(source) && IsPaused(source))
                    {
                        // An earlier download in this batch was throttled by the source's image host: do not knock again.
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    var (outcome, throttle) = await HandleOrThrottleAsync(new BackfillRecipeImageCommand(recipe.RecipeId, photo), cancellationToken);
                    if (throttle is not null)
                    {
                        // The image host answered 429: pause the photo's source, leave the recipe undecided (not marked) and do
                        // not count the download against the budget.
                        var paused = source ?? PhotoSearchSourceNames.OfSlug(photo?.Slug) ?? string.Empty;
                        Pause(paused, throttle.RetryAfter);
                        throttledDownloads.Add(paused);
                        LogDownloadThrottled(logger, paused, throttle.RetryAfter.TotalMinutes);
                        undecided.Add(recipe.RecipeId);
                        continue;
                    }

                    handled++;
                    if (source is not null && outcome != BackfillOutcome.NoMatch)
                    {
                        // Matched, Failed or Skipped: the file was (probably) fetched from the source's servers either way.
                        // Skipped (an admin uploaded a photo meanwhile) counts as handled but not matched: the recipe has
                        // its photo, is no longer pending, and the upload handler already refreshed the index.
                        _budget?.RecordDownload(source);
                    }

                    if (outcome == BackfillOutcome.Matched)
                    {
                        matched++;
                        matchedIds.Add(recipe.RecipeId);
                    }

                    if (photo is not null)
                    {
                        // Be polite to the photo source after every download.
                        await Task.Delay(settings.ThrottleDelay, timeProvider, cancellationToken);
                    }
                }
            }

            await RefreshIndexAsync(matchedIds, cancellationToken);

            // Nothing could be decided and every search source is paused: reading further batches would only pile up
            // undecided recipes. Stop the run and come back when the first source is usable again.
            if (handled == handledBefore && AllSourcesPaused())
            {
                var wait = UntilFirstSourceResumes(settings);
                LogRunFinished(logger, handled, matched, undecided.Count, "every photo search source is paused", wait.TotalMinutes);
                return wait;
            }
        }

        // The loop ends either because the run cap was reached (work probably left) or because the last read had nothing new
        // (queue empty; recipes only undecided in this run do not count as work left).
        var capReached = handled >= settings.MaxRecipesPerRun;
        var sleep = capReached ? settings.RunCooldown : settings.IdleInterval;
        LogRunFinished(logger, handled, matched, undecided.Count, capReached ? "run cap reached, cooldown" : "queue empty, idle", sleep.TotalMinutes);
        return sleep;
    }

    /// <summary>
    /// The candidates of one recipe: the FoodiesFeed shortlist, then, when search is on, the hits of <b>every</b> search
    /// source in <c>Search:Order</c> that is not paused (a source is asked even when earlier ones already found plenty; the
    /// sources are skipped only when the shortlist alone fills the cap). Per source: the full-title query, and the core-dish
    /// query only when the full title kept fewer than <see cref="CoreQueryBelow"/>; each answer is re-scored against the
    /// title with a throwaway <see cref="PhotoCandidateIndex"/> (<c>Search:PerSourceMax</c>, <c>Search:MinScore</c>) to drop
    /// junk. The shortlist comes first, then the sources' hits round-robin by rank in source order; deduplicated by slug, at
    /// most <see cref="PhotoPickLimits.MaxCandidates"/>. <c>Incomplete</c> is true when a source that should have been
    /// asked was paused, throttled or failed.
    /// </summary>
    private async Task<GatheredCandidates> GatherCandidatesAsync(
        PendingRecipeImage recipe,
        PhotoCandidateIndex photos,
        RecipeImageOptions settings,
        CancellationToken cancellationToken)
    {
        var shortlist = photos.Shortlist(recipe.TitleEn, settings.ShortlistSize, settings.MinShortlistScore);
        if (_sources.Count == 0)
        {
            return new GatheredCandidates(shortlist, EmptySources, Incomplete: false);
        }

        var merged = new List<ScoredPhoto>(shortlist.Take(PhotoPickLimits.MaxCandidates));
        var slugs = new HashSet<string>(merged.Select(c => c.Photo.Slug), StringComparer.Ordinal);
        var sourceBySlug = new Dictionary<string, string>(StringComparer.Ordinal);
        var queries = PhotoSearchQuery.Build(recipe.TitleEn);
        if (merged.Count >= PhotoPickLimits.MaxCandidates || queries.Count == 0)
        {
            // No room for a search hit (the shortlist alone fills the cap), or nothing to search for.
            return new GatheredCandidates(merged, EmptySources, Incomplete: false);
        }

        // Every usable source is asked, whatever the others found: a recipe searched again has usually failed on the
        // first source already, so the later ones must always get their turn.
        var incomplete = false;
        var perSource = new List<(string Source, IReadOnlyList<ScoredPhoto> Kept)>(_sources.Count);
        foreach (var source in _sources)
        {
            if (IsPaused(source.Name))
            {
                incomplete = true;
                continue;
            }

            var (kept, complete) = await SearchSourceAsync(source, recipe.TitleEn, queries, settings.Search, cancellationToken);
            incomplete |= !complete;
            perSource.Add((source.Name, kept));
        }

        // Merged round-robin (each source's best, then each source's second, ...), so that no source crowds the others out of
        // the cap.
        var rounds = perSource.Count == 0 ? 0 : perSource.Max(s => s.Kept.Count);
        for (var rank = 0; rank < rounds && merged.Count < PhotoPickLimits.MaxCandidates; rank++)
        {
            foreach (var (name, kept) in perSource)
            {
                if (merged.Count >= PhotoPickLimits.MaxCandidates)
                {
                    break;
                }

                if (rank < kept.Count && slugs.Add(kept[rank].Photo.Slug))
                {
                    merged.Add(kept[rank]);
                    sourceBySlug[kept[rank].Photo.Slug] = name;
                }
            }
        }

        return new GatheredCandidates(merged, sourceBySlug, incomplete);
    }

    /// <summary>The re-scored hits of one source for a recipe; <c>Complete</c> is false when the source stopped answering.</summary>
    private async Task<(IReadOnlyList<ScoredPhoto> Kept, bool Complete)> SearchSourceAsync(
        IPhotoSearchSource source,
        string titleEn,
        IReadOnlyList<string> queries,
        PhotoSearchOptions search,
        CancellationToken cancellationToken)
    {
        var kept = new List<ScoredPhoto>();
        var coreBelow = Math.Min(CoreQueryBelow, search.PerSourceMax);
        for (var i = 0; i < queries.Count; i++)
        {
            if (i > 0 && kept.Count >= coreBelow)
            {
                break;
            }

            var hits = await TrySearchAsync(source, queries[i], cancellationToken);
            if (hits is null)
            {
                return (kept, false);
            }

            foreach (var scored in PhotoCandidateIndex.Build(hits).Shortlist(titleEn, search.PerSourceMax, search.MinScore))
            {
                if (kept.Count < search.PerSourceMax
                    && kept.TrueForAll(k => !string.Equals(k.Photo.Slug, scored.Photo.Slug, StringComparison.Ordinal)))
                {
                    kept.Add(scored);
                }
            }
        }

        return (kept, true);
    }

    /// <summary>
    /// One search. A short throttle (up to <see cref="MaxInlineThrottleWait"/>) is waited out once in place, so a brief
    /// local-limiter pause does not leave a whole batch undecided; a longer one pauses the source for its RetryAfter; any
    /// other failure pauses it for <see cref="SourceFailurePause"/>. Returns null when the source is paused; only
    /// cancellation escapes. The source is never asked before its RetryAfter has passed.
    /// </summary>
    private async Task<IReadOnlyList<StockPhoto>?> TrySearchAsync(IPhotoSearchSource source, string query, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await source.SearchAsync(query, SearchHitsPerQuery, cancellationToken);
            }
            catch (PhotoSourceThrottledException ex)
            {
                if (attempt == 1 && ex.RetryAfter <= MaxInlineThrottleWait)
                {
                    LogSourceWaiting(logger, source.Name, ex.RetryAfter.TotalSeconds);
                    await Task.Delay(ex.RetryAfter, timeProvider, cancellationToken);
                    continue;
                }

                Pause(source.Name, ex.RetryAfter);
                LogSourceThrottled(logger, source.Name, ex.RetryAfter.TotalMinutes);
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A failing search source must never stop the run; it is paused and logged.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Pause(source.Name, SourceFailurePause);
                LogSourceFailed(logger, ex, source.Name, SourceFailurePause.TotalMinutes);
                return null;
            }
        }
    }

    /// <summary>Resolves the search sources in use, in order (once, at start-up), and the download budget.</summary>
    private void ResolveSearchSources(RecipeImageOptions settings)
    {
        using var scope = scopes.CreateScope();
        _budget = scope.ServiceProvider.GetService<PhotoSourceBudget>();
        if (settings.Search is not { Enabled: true } search)
        {
            LogSearchDisabled(logger);
            return;
        }

        var registered = scope.ServiceProvider.GetServices<IPhotoSearchSource>().ToList();
        var ordered = new List<IPhotoSearchSource>();
        foreach (var name in search.EffectiveOrder())
        {
            var source = registered.Find(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                LogSourceNotConfigured(logger, name);
            }
            else
            {
                ordered.Add(source);
            }
        }

        _sources = ordered;
        LogSearchSources(logger, ordered.Count, string.Join(", ", ordered.Select(s => s.Name)));
    }

    private void Pause(string source, TimeSpan wait)
    {
        var until = timeProvider.GetUtcNow() + wait;
        if (!_pausedUntil.TryGetValue(source, out var current) || until > current)
        {
            _pausedUntil[source] = until;
        }
    }

    private bool IsPaused(string source) =>
        _pausedUntil.TryGetValue(source, out var until) && timeProvider.GetUtcNow() < until;

    private bool AllSourcesPaused() => _sources.Count > 0 && _sources.All(s => IsPaused(s.Name));

    /// <summary>The sleep until the first paused source is usable again, between <see cref="MinThrottledSleep"/> and the idle interval.</summary>
    private TimeSpan UntilFirstSourceResumes(RecipeImageOptions settings)
    {
        var now = timeProvider.GetUtcNow();
        var first = _sources.Select(s => _pausedUntil.GetValueOrDefault(s.Name, now)).Min();
        var wait = first - now;
        if (wait < MinThrottledSleep)
        {
            return MinThrottledSleep;
        }

        return wait > settings.IdleInterval ? settings.IdleInterval : wait;
    }

    private async Task<IReadOnlyList<PendingRecipeImage>> ReadPendingAsync(RecipeImageOptions settings, int take, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<IRecipeImageQueue>();
        return await queue.GetPendingAsync(take, timeProvider.GetUtcNow() - settings.RetryNoMatchAfter, cancellationToken);
    }

    private async Task<IReadOnlyDictionary<string, string?>> PickAsync(
        List<(PendingRecipeImage Recipe, IReadOnlyList<ScoredPhoto> Candidates)> batch,
        CancellationToken cancellationToken)
    {
        var requests = batch
            .Select(item => new PhotoPickRequest(
                RecipeRef(item.Recipe.RecipeId),
                item.Recipe.TitleEn,
                item.Recipe.Course?.ToString(),
                [.. item.Candidates.Select(c => new PhotoCandidate(c.Photo.Slug, c.Photo.Title))]))
            .ToList();

        await using var scope = scopes.CreateAsyncScope();
        var picker = scope.ServiceProvider.GetRequiredService<IRecipePhotoPicker>();
        var picks = await picker.PickAsync(requests, cancellationToken);
        return picks.ToDictionary(p => p.RecipeRef, p => p.Slug, StringComparer.Ordinal);
    }

    /// <summary>Runs the handler for one recipe in its own scope. A failure is logged and counts as Failed; cancellation escapes.</summary>
    private async Task<BackfillOutcome> HandleAsync(BackfillRecipeImageCommand command, CancellationToken cancellationToken) =>
        (await HandleOrThrottleAsync(command, cancellationToken)).Outcome;

    /// <summary>
    /// <see cref="HandleAsync"/>, except that a throttled download of a search source's photo (the handler did not mark the
    /// recipe) is returned as <c>Throttle</c> (its Outcome is then meaningless) instead of counting as Failed.
    /// </summary>
    private async Task<(BackfillOutcome Outcome, PhotoSourceThrottledException? Throttle)> HandleOrThrottleAsync(
        BackfillRecipeImageCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<BackfillRecipeImageHandler>();
            return (await handler.HandleAsync(command, cancellationToken), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PhotoSourceThrottledException ex)
        {
            return (BackfillOutcome.Failed, ex);
        }
#pragma warning disable CA1031 // One recipe must never stop the run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRecipeFailed(logger, ex, command.RecipeId);
            return (BackfillOutcome.Failed, null);
        }
    }

    /// <summary>Makes the recipes that just got a photo show it on cards (the index holds <c>ImageKey</c>). Best effort.</summary>
    private async Task RefreshIndexAsync(List<Guid> recipeIds, CancellationToken cancellationToken)
    {
        if (recipeIds.Count == 0)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var refresher = scope.ServiceProvider.GetRequiredService<CatalogueIndexRefresher>();
            await refresher.RefreshRecipesAsync(recipeIds, cancellationToken);
            LogIndexRefreshed(logger, recipeIds.Count);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // The photos are saved; the index catches up at the next reload.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogIndexRefreshFailed(logger, ex);
        }
        finally
        {
            recipeIds.Clear();
        }
    }

    private TimeSpan UntilNextUtcDay()
    {
        var now = timeProvider.GetUtcNow();
        var midnight = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        return midnight - now + MidnightSlack;
    }

    private static string RecipeRef(Guid recipeId) => recipeId.ToString("D");

    private static readonly IReadOnlyDictionary<string, string> EmptySources = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The candidates of one recipe, the search source of each search hit (by slug), and whether a source could not run.</summary>
    private sealed record GatheredCandidates(
        IReadOnlyList<ScoredPhoto> Candidates,
        IReadOnlyDictionary<string, string> SourceBySlug,
        bool Incomplete);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo search sources are off (RecipeImages:Search:Enabled is false)")]
    private static partial void LogSearchDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo search uses {Count} sources: {Sources}")]
    private static partial void LogSearchSources(ILogger logger, int count, string sources);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo search source {Source} is in RecipeImages:Search:Order but not configured (no API key, or not enabled); skipped")]
    private static partial void LogSourceNotConfigured(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo search source {Source} is throttled; waiting {Seconds:F0} s")]
    private static partial void LogSourceWaiting(ILogger logger, string source, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo search source {Source} is throttled; skipped for {Minutes:F1} min")]
    private static partial void LogSourceThrottled(ILogger logger, string source, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo search source {Source} failed; skipped for {Minutes:F0} min")]
    private static partial void LogSourceFailed(ILogger logger, Exception exception, string source, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The image host of photo search source {Source} is throttled; the source is paused for {Minutes:F1} min and its picks stay undecided")]
    private static partial void LogDownloadThrottled(ILogger logger, string source, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo search source {Source} reached its daily download cap; its picks wait {Hours:F1} h")]
    private static partial void LogDownloadCapReached(ILogger logger, string source, double hours);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo backfill is disabled (RecipeImages:Enabled is false)")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe photo backfill is enabled but IRecipeImageQueue or IRecipePhotoPicker is not registered; it does not run")]
    private static partial void LogMissingPorts(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo backfill started (batch {BatchSize}, at most {MaxRecipes} recipes per run)")]
    private static partial void LogStarted(ILogger logger, int batchSize, int maxRecipes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo backfill run finished: {Handled} recipes handled, {Matched} photos stored, {Undecided} left undecided; {Reason}, next run in {Minutes:F0} min")]
    private static partial void LogRunFinished(ILogger logger, int handled, int matched, int undecided, string reason, double minutes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe photo backfill sleeping {Minutes:F0} min")]
    private static partial void LogSleeping(ILogger logger, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stock photo catalogue load failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogCatalogueFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe photo backfill cycle failed; trying again in {Minutes:F0} min")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI daily budget is used up; recipe photo backfill pauses for {Hours:F1} h (until the next UTC day)")]
    private static partial void LogBudgetExceeded(ILogger logger, double hours);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The photo picker failed; the batch stays undecided and is tried again in {Minutes:F0} min")]
    private static partial void LogPickerFailed(ILogger logger, Exception exception, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe {RecipeId}: the photo backfill failed unexpectedly")]
    private static partial void LogRecipeFailed(ILogger logger, Exception exception, Guid recipeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalogue index refreshed for {Count} recipes with new photos")]
    private static partial void LogIndexRefreshed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the catalogue index after new photos failed; it catches up at the next reload")]
    private static partial void LogIndexRefreshFailed(ILogger logger, Exception exception);
}
