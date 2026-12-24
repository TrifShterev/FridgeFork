using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Infrastructure.Auth;

namespace FridgeFork.Api.Nutrition;

/// <summary>
/// The background nutrition recalculation (nutrition plan section 5.5). It does <b>not</b> poll: it waits in memory for the
/// <see cref="NutritionRecalcSignal"/>, then empties the queue (<see cref="NutritionRecalcDrain"/>: stale rows, rows of an
/// older calculation version, recipes without a row; batches of <c>Nutrition:RecalcBatchSize</c>, default 500), and waits
/// again without touching the database.
/// <list type="bullet">
/// <item>Signals come from every handler that queues a recipe, and from <c>StartupWarmup</c> once the catalogue index is
/// loaded (so a patch is never lost to the first load). A signal during a drain causes one more drain.</item>
/// <item>A failing drain is retried after 30 s, doubling, at most <see cref="MaxRetries"/> times (about 15 minutes in all).
/// Then it waits for the next signal; the daily job (<c>POST /ops/jobs/nutrition-recalc</c>) is the safety net.</item>
/// <item>Off with <c>Nutrition:RecalcEnabled = false</c> (the Testing profile; a test turns it on): no drain after start-up
/// either.</item>
/// <item>When <see cref="INutritionInputReader"/> or <see cref="IRecipeNutritionStore"/> is not registered it logs once and
/// stops. It does nothing inside the build-time OpenAPI generator.</item>
/// </list>
/// </summary>
internal sealed partial class NutritionRecalcWorker(
    IServiceProviderIsService isService,
    NutritionOptions options,
    NutritionRecalcSignal signal,
    NutritionRecalcDrain drain,
    CatalogueIndex index,
    TimeProvider timeProvider,
    ILogger<NutritionRecalcWorker> logger) : BackgroundService
{
    /// <summary>Retries after a failed drain before the worker waits for the next signal.</summary>
    internal const int MaxRetries = 5;

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.RecalcEnabled || AuthStartupCheck.IsOpenApiGeneration)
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
            while (true)
            {
                await signal.WaitAsync(stoppingToken);

                // Before the index is loaded there is nothing to patch; StartupWarmup signals again when it is.
                if (index.IsReady)
                {
                    await DrainAsync(stoppingToken);
                }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One drain with its bounded retries.</summary>
    private async Task DrainAsync(CancellationToken stoppingToken)
    {
        var delay = FirstRetryDelay;
        for (var retries = 0; ; retries++)
        {
            Exception? error = null;
            try
            {
                var result = await drain.DrainAsync(budget: null, stoppingToken);
                if (result.Calculated > 0 || result.Failed > 0 || result.Deferred > 0)
                {
                    LogDrained(logger, result.Calculated, result.Failed, result.Deferred);
                }

                if (!result.GaveUp)
                {
                    return;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                error = ex;
            }

            if (retries >= MaxRetries)
            {
                LogStoppedRetrying(logger, error, retries + 1);
                return;
            }

            LogDrainFailed(logger, error, delay.TotalSeconds);
            await Task.Delay(delay, timeProvider, stoppingToken);
            delay *= 2;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No nutrition input reader or store is registered; the nutrition recalculation worker stops")]
    private static partial void LogNoStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nutrition recalculation: {Calculated} calculated, {Failed} failed, {Deferred} backing off")]
    private static partial void LogDrained(ILogger logger, int calculated, int failed, int deferred);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition recalculation failed; retrying in {DelaySeconds} s")]
    private static partial void LogDrainFailed(ILogger logger, Exception? exception, double delaySeconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Nutrition recalculation failed {Attempts} times; waiting for the next change or the daily job")]
    private static partial void LogStoppedRetrying(ILogger logger, Exception? exception, int attempts);
}
