using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;

namespace FridgeFork.Api.Nutrition;

/// <summary>
/// The background nutrition recalculation (nutrition plan section 5.5). Every <c>Nutrition:RecalcIntervalSeconds</c>
/// (default 30) it runs one <see cref="NutritionRecalcQueue"/> tick in its own scope: up to <c>Nutrition:RecalcBatchSize</c>
/// (default 500) stale rows, rows of an older calculation version and recipes without a row are recalculated, stored and
/// patched into the catalogue index. While a tick finds a full batch, the next one follows after one second. Recipes that keep failing
/// back off in memory; a failing tick backs off (interval doubling to 10 minutes).
/// <list type="bullet">
/// <item>Off with <c>Nutrition:RecalcEnabled = false</c> (the Testing profile; a test turns it on).</item>
/// <item>Nothing touches the database before <c>Nutrition:RecalcInitialDelaySeconds</c> (default 30), so start-up and the
/// build-time OpenAPI run stay database-free; ticks wait until the catalogue index is loaded (so a patch is never lost to
/// the first load).</item>
/// <item>When <see cref="INutritionInputReader"/> or <see cref="IRecipeNutritionStore"/> is not registered it logs once and
/// stops.</item>
/// </list>
/// </summary>
internal sealed partial class NutritionRecalcWorker(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    NutritionOptions options,
    NutritionRecalcQueue queue,
    CatalogueIndex index,
    TimeProvider timeProvider,
    ILogger<NutritionRecalcWorker> logger) : BackgroundService
{
    private static readonly TimeSpan MaxFailureDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BacklogPause = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.RecalcEnabled)
        {
            return;
        }

        if (!isService.IsService(typeof(INutritionInputReader)) || !isService.IsService(typeof(IRecipeNutritionStore)))
        {
            LogNoStore(logger);
            return;
        }

        try
        {
            await Task.Delay(options.InitialDelay, timeProvider, stoppingToken);
            var failureDelay = options.Interval;
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = options.Interval;
                if (index.IsReady)
                {
                    try
                    {
                        var tick = await RunOnceAsync(stoppingToken);
                        failureDelay = options.Interval;
                        if (tick.DidWork)
                        {
                            LogTick(logger, tick.Calculated, tick.Failed, tick.Missing, tick.Deferred, tick.BatchFailed);
                        }

                        // A full, successful batch means more is waiting: carry on after a short breath instead of the interval.
                        if (!tick.BatchFailed && tick.Calculated + tick.Failed > 0 && tick.Queued - tick.Deferred >= queue.CurrentBatchSize)
                        {
                            wait = BacklogPause;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                    {
                        LogTickFailed(logger, ex, failureDelay.TotalSeconds);
                        wait = failureDelay;
                        failureDelay = TimeSpan.FromTicks(Math.Min(failureDelay.Ticks * 2, MaxFailureDelay.Ticks));
                    }
                }

                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, timeProvider, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One tick in its own scope.</summary>
    internal async Task<NutritionQueueTick> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        return await queue.RunOnceAsync(
            services.GetRequiredService<IRecipeNutritionStore>(),
            services.GetRequiredService<NutritionRecalculator>(),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No nutrition input reader or store is registered; the nutrition recalculation worker stops")]
    private static partial void LogNoStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nutrition recalculation: {Calculated} calculated, {Failed} failed, {Missing} missing, {Deferred} backing off, batch failed: {BatchFailed}")]
    private static partial void LogTick(ILogger logger, int calculated, int failed, int missing, int deferred, bool batchFailed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition recalculation tick failed; retrying in {DelaySeconds} s")]
    private static partial void LogTickFailed(ILogger logger, Exception exception, double delaySeconds);
}
