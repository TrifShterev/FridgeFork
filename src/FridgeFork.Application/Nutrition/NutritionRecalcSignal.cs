using System.Threading.Channels;
using FridgeFork.Application.Abstractions.Nutrition;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Wakes the in-process nutrition recalculation: "the queue may hold work". Singleton. Nothing polls the queue, so every
/// change that queues a recipe calls <see cref="Set"/> <b>after</b> it was saved (see <see cref="NutritionStaleMarker"/> and
/// the callers of this class); the daily job (<c>POST /ops/jobs/nutrition-recalc</c>) catches what another process queued.
/// <para>
/// It holds at most one pending signal. Setting it again before the worker wakes changes nothing (the queue lives in the
/// database). A signal set while the worker drains the queue stays pending, so the worker drains once more and a change
/// that landed after its last queue read is not lost.
/// </para>
/// </summary>
public sealed class NutritionRecalcSignal
{
    private readonly Channel<bool> _pending = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Asks for a drain of the queue. Never blocks, never throws, makes no database call.</summary>
    public void Set() => _pending.Writer.TryWrite(true);

    /// <summary>Waits for a signal and takes it (in memory; no database access).</summary>
    public async Task WaitAsync(CancellationToken cancellationToken) => await _pending.Reader.ReadAsync(cancellationToken);
}

/// <summary>
/// Marks the stored nutrition of every recipe that uses changed products stale and wakes the recalculation. For handlers that
/// change a nutrition input of a product outside the nutrition review (the reviewed typical pack). Best effort after the
/// commit: a failure is logged, never thrown, and the request's cancellation is ignored. Scoped.
/// </summary>
public sealed partial class NutritionStaleMarker(
    NutritionRecalcSignal signal,
    ILogger<NutritionStaleMarker> logger,
    IRecipeNutritionStore? store = null)
{
    /// <summary>Marks the recipes that use <paramref name="productIds"/>; returns the rows marked, or null when it failed or no store is registered.</summary>
    public async Task<int?> MarkByProductsAsync(IReadOnlyCollection<Guid> productIds)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (store is null)
        {
            return null;
        }

        try
        {
            var marked = await store.MarkStaleByProductsAsync(productIds, CancellationToken.None);
            signal.Set();
            return marked;
        }
#pragma warning disable CA1031 // The change already committed; a failed stale mark must not fail the response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogMarkFailed(logger, ex, productIds.Count);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marking recipe nutrition stale for {ProductCount} products failed; their recipes keep the old values until the products change again")]
    private static partial void LogMarkFailed(ILogger logger, Exception exception, int productCount);
}
