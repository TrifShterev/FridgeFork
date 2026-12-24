using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Nutrition;

/// <summary>What one <see cref="NutritionRecalcQueue.RunOnceAsync"/> did.</summary>
/// <param name="Queued">Ids the queue returned.</param>
/// <param name="Deferred">Ids skipped because they are backing off after failures.</param>
/// <param name="Calculated">Recipes calculated and stored.</param>
/// <param name="Failed">Recipes whose calculation threw (now backing off).</param>
/// <param name="Missing">Ids that no longer exist.</param>
/// <param name="BatchFailed">The read or store of the batch threw (the next tick uses a smaller batch).</param>
public sealed record NutritionQueueTick(int Queued, int Deferred, int Calculated, int Failed, int Missing, bool BatchFailed)
{
    /// <summary>True when the tick found work it could run (a full batch suggests more is waiting).</summary>
    public bool DidWork => Calculated > 0 || Failed > 0 || BatchFailed;
}

/// <summary>
/// One tick of the background recalculation (plan section 5.5): up to <see cref="NutritionOptions.BatchSize"/> ids from
/// <see cref="IRecipeNutritionStore.ReadRecalculationQueueAsync"/> (stale rows, rows of an older
/// <see cref="NutritionCalculator.Version"/>, recipes without a row), recalculated through <see cref="NutritionRecalculator"/>
/// (which patches the catalogue index). Singleton: it keeps, in memory only, the guard against looping on recipes that keep
/// failing.
/// <list type="bullet">
/// <item><b>A recipe whose calculation throws</b> backs off: it is skipped for <see cref="NutritionOptions.FirstBackoff"/>,
/// then 2, 4, ... times that, up to <see cref="NutritionOptions.MaxBackoff"/>; a later success clears it. The queue read asks for extra ids to step over the
/// waiting ones (at most 500).</item>
/// <item><b>A batch whose read or store throws</b> is retried next tick with half the batch size, down to one recipe; a
/// single recipe that still fails backs off like above. Each success doubles the size back to the configured one.</item>
/// <item>A failing queue read throws to the caller (the worker backs off, a bounded number of times).</item>
/// <item>Ticks never overlap: the worker and the daily job take turns, so no recipe is calculated twice at once.</item>
/// </list>
/// The queue cannot tell why a recipe is queued, so history rows from the worker carry the trigger
/// <see cref="NutritionTrigger.Mapping"/>.
/// </summary>
public sealed partial class NutritionRecalcQueue(NutritionOptions options, TimeProvider timeProvider, ILogger<NutritionRecalcQueue> logger)
{
    /// <summary>Above this many tracked recipes, entries whose wait is over are dropped.</summary>
    private const int MaxTracked = 10_000;

    private readonly SemaphoreSlim _oneTick = new(1, 1);
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, (int Failures, DateTimeOffset RetryAt)> _backoff = [];
    private int _batchSize = options.BatchSize;

    /// <summary>Recipes currently backing off (for logs and tests).</summary>
    public int BackingOff
    {
        get
        {
            lock (_lock)
            {
                var now = timeProvider.GetUtcNow();
                return _backoff.Values.Count(v => v.RetryAt > now);
            }
        }
    }

    /// <summary>The batch size the next tick uses.</summary>
    public int CurrentBatchSize
    {
        get
        {
            lock (_lock)
            {
                return _batchSize;
            }
        }
    }

    /// <summary>Runs one tick with the scoped <paramref name="store"/> and <paramref name="recalculator"/>.</summary>
    public async Task<NutritionQueueTick> RunOnceAsync(
        IRecipeNutritionStore store, NutritionRecalculator recalculator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(recalculator);

        await _oneTick.WaitAsync(cancellationToken);
        try
        {
            return await RunTickAsync(store, recalculator, cancellationToken);
        }
        finally
        {
            _oneTick.Release();
        }
    }

    private async Task<NutritionQueueTick> RunTickAsync(
        IRecipeNutritionStore store, NutritionRecalculator recalculator, CancellationToken cancellationToken)
    {
        int batch;
        int waiting;
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            batch = _batchSize;
            waiting = _backoff.Values.Count(v => v.RetryAt > now);
        }

        var take = Math.Clamp(batch + waiting, 1, NutritionRecalculationService.BatchSize);
        var ids = await store.ReadRecalculationQueueAsync(NutritionCalculator.Version, take, cancellationToken);

        List<Guid> due;
        lock (_lock)
        {
            due = [.. ids.Where(id => !(_backoff.TryGetValue(id, out var entry) && entry.RetryAt > now)).Take(batch)];
        }

        var deferred = ids.Count - due.Count;
        if (due.Count == 0)
        {
            if (ids.Count > 0 && ids.Count == take)
            {
                LogQueueBlocked(logger, ids.Count);
            }

            return new NutritionQueueTick(ids.Count, deferred, 0, 0, 0, false);
        }

        NutritionRecalculationRun run;
        try
        {
            run = await recalculator.RecalculateAsync(due, NutritionTrigger.Mapping, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            lock (_lock)
            {
                if (due.Count > 1)
                {
                    _batchSize = Math.Max(1, due.Count / 2);
                }
                else
                {
                    FailLocked(due[0], now);
                }
            }

            LogBatchFailed(logger, ex, due.Count);
            return new NutritionQueueTick(ids.Count, deferred, 0, 0, 0, true);
        }

        lock (_lock)
        {
            var failed = run.FailedIds.ToHashSet();
            foreach (var id in due)
            {
                if (failed.Contains(id))
                {
                    FailLocked(id, now);
                }
                else
                {
                    _backoff.Remove(id);
                }
            }

            _batchSize = Math.Min(options.BatchSize, Math.Max(1, _batchSize) * 2);
            if (_backoff.Count > MaxTracked)
            {
                foreach (var expired in _backoff.Where(e => e.Value.RetryAt <= now).Select(e => e.Key).ToList())
                {
                    _backoff.Remove(expired);
                }
            }
        }

        return new NutritionQueueTick(ids.Count, deferred, run.Calculated, run.Failed, run.Missing, false);
    }

    private void FailLocked(Guid recipeId, DateTimeOffset now)
    {
        var failures = (_backoff.TryGetValue(recipeId, out var entry) ? entry.Failures : 0) + 1;
        var ticks = NutritionOptions.FirstBackoff.Ticks * Math.Pow(2, Math.Min(failures - 1, 20));
        var delay = TimeSpan.FromTicks((long)Math.Min(ticks, options.MaxBackoff.Ticks));
        _backoff[recipeId] = (failures, now + delay);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition recalculation batch of {RecipeCount} recipes failed; the next tick retries with a smaller batch")]
    private static partial void LogBatchFailed(ILogger logger, Exception exception, int recipeCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "All {RecipeCount} queued recipes are backing off after failures; the nutrition queue waits for them")]
    private static partial void LogQueueBlocked(ILogger logger, int recipeCount);
}
