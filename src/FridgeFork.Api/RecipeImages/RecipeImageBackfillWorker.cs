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
/// memory, let the picker choose (one call per batch; the model sees only the shortlist);</item>
/// <item>per recipe, in its own scope, run <see cref="BackfillRecipeImageHandler"/> (download, re-encode, store, save), pausing
/// <see cref="RecipeImageOptions.ThrottleDelay"/> after each download;</item>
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

        // Recipes left undecided this run (the picker skipped them): not asked again until the next run.
        var undecided = new HashSet<Guid>();
        while (handled < settings.MaxRecipesPerRun)
        {
            var take = Math.Min(settings.BatchSize, settings.MaxRecipesPerRun - handled);
            var pending = await ReadPendingAsync(settings, take + undecided.Count, cancellationToken);
            var batch = pending.Where(p => !undecided.Contains(p.RecipeId)).Take(take).ToList();
            if (batch.Count == 0)
            {
                break;
            }

            // Shortlist in memory. A recipe with no candidate is a decision right away: NoMatch.
            var withCandidates = new List<(PendingRecipeImage Recipe, IReadOnlyList<ScoredPhoto> Candidates)>();
            var matchedIds = new List<Guid>();
            foreach (var recipe in batch)
            {
                var candidates = photos.Shortlist(recipe.TitleEn, settings.ShortlistSize, settings.MinShortlistScore);
                if (candidates.Count == 0)
                {
                    await HandleAsync(new BackfillRecipeImageCommand(recipe.RecipeId, null), cancellationToken);
                    handled++;
                }
                else
                {
                    withCandidates.Add((recipe, candidates));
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

                    var outcome = await HandleAsync(new BackfillRecipeImageCommand(recipe.RecipeId, photo), cancellationToken);
                    handled++;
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
        }

        // The loop ends either because the run cap was reached (work probably left) or because the last read had nothing new
        // (queue empty; recipes only undecided in this run do not count as work left).
        var capReached = handled >= settings.MaxRecipesPerRun;
        var sleep = capReached ? settings.RunCooldown : settings.IdleInterval;
        LogRunFinished(logger, handled, matched, undecided.Count, capReached ? "run cap reached, cooldown" : "queue empty, idle", sleep.TotalMinutes);
        return sleep;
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
    private async Task<BackfillOutcome> HandleAsync(BackfillRecipeImageCommand command, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<BackfillRecipeImageHandler>();
            return await handler.HandleAsync(command, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // One recipe must never stop the run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRecipeFailed(logger, ex, command.RecipeId);
            return BackfillOutcome.Failed;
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
