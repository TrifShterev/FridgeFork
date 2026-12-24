using FridgeFork.Application.Abstractions.Nutrition;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Application.Nutrition;

/// <summary>What one <see cref="NutritionRecalcDrain.DrainAsync"/> did.</summary>
/// <param name="Calculated">Recipes calculated and stored.</param>
/// <param name="Failed">Recipes whose calculation threw (they back off in memory).</param>
/// <param name="Deferred">Queued recipes skipped at the end because they are backing off after earlier failures.</param>
/// <param name="MoreRemains">The time budget (or the safety limit) ended the drain before the queue was empty.</param>
/// <param name="GaveUp">Batches kept failing (read or store); the queue still holds them.</param>
public sealed record NutritionDrainResult(int Calculated, int Failed, int Deferred, bool MoreRemains, bool GaveUp);

/// <summary>
/// Empties the recalculation queue: runs <see cref="NutritionRecalcQueue"/> ticks (each in its own scope) until a tick finds
/// nothing it can run. Covers stale rows, rows of an older <see cref="NutritionCalculator.Version"/> and recipes without a
/// row. Shared by the API's in-process worker (after a signal) and the daily job. Singleton. A failing queue read throws to
/// the caller; a failing batch is retried with half the size, a bounded number of times in a row.
/// </summary>
public sealed class NutritionRecalcDrain(IServiceScopeFactory scopes, NutritionRecalcQueue queue, TimeProvider timeProvider)
{
    /// <summary>Failed batches in a row before the drain gives up (500 halves down to 1 in nine).</summary>
    public const int MaxBatchFailures = 20;

    /// <summary>A safety limit, so a queue that never empties cannot keep the database busy for ever.</summary>
    public const int MaxTicks = 2_000;

    /// <summary>The breath between two batches, so a long backlog does not starve requests.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    /// <summary>Drains the queue; stops early when <paramref name="budget"/> has passed (null: no time limit).</summary>
    public async Task<NutritionDrainResult> DrainAsync(TimeSpan? budget, CancellationToken cancellationToken)
    {
        int calculated = 0, failed = 0, deferred = 0, batchFailures = 0;
        var started = timeProvider.GetTimestamp();
        for (var ticks = 0; ticks < MaxTicks; ticks++)
        {
            if (budget is { } limit && timeProvider.GetElapsedTime(started) >= limit)
            {
                return new NutritionDrainResult(calculated, failed, deferred, MoreRemains: true, GaveUp: false);
            }

            var tick = await RunTickAsync(cancellationToken);
            calculated += tick.Calculated;
            failed += tick.Failed;
            deferred = tick.Deferred;
            if (tick.BatchFailed)
            {
                if (++batchFailures >= MaxBatchFailures)
                {
                    return new NutritionDrainResult(calculated, failed, deferred, MoreRemains: true, GaveUp: true);
                }
            }
            else if (tick.Calculated + tick.Failed == 0)
            {
                // Empty, or only recipes that are backing off or no longer exist: the next signal or daily job tries again.
                return new NutritionDrainResult(calculated, failed, deferred, MoreRemains: false, GaveUp: false);
            }
            else
            {
                batchFailures = 0;
            }

            await Task.Delay(Pause, timeProvider, cancellationToken);
        }

        return new NutritionDrainResult(calculated, failed, deferred, MoreRemains: true, GaveUp: false);
    }

    private async Task<NutritionQueueTick> RunTickAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        return await queue.RunOnceAsync(
            services.GetRequiredService<IRecipeNutritionStore>(),
            services.GetRequiredService<NutritionRecalculator>(),
            cancellationToken);
    }
}
