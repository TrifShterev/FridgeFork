using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Ratings;

namespace FridgeFork.Api.Ratings;

/// <summary>
/// Loads the <see cref="RecipeRatingCache"/> after start-up, then reloads it every
/// <see cref="RecipeRatingCache.ReloadInterval"/> (10 minutes): that picks up votes made on other replicas and drops votes
/// of accounts soft-deleted or erased since. It never blocks or crashes the host: a failed load is logged and retried
/// with back-off (2 s doubling to 60 s) until it succeeds, then the normal interval resumes. Until the first load, cards
/// carry no rating badge and recipe pages show a zero count. When no <see cref="IRecipeRatingStore"/> is registered
/// (before domain-data's <c>AddPersistence()</c> provides it) it logs a warning once and stops.
/// </summary>
internal sealed partial class RecipeRatingCacheWorker(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    TimeProvider timeProvider,
    ILogger<RecipeRatingCacheWorker> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting before touching the database.
        await Task.Yield();

        if (!isService.IsService(typeof(IRecipeRatingStore)))
        {
            LogNoStore(logger);
            return;
        }

        var retryDelay = FirstRetryDelay;
        var attempt = 0;
        var loadedOnce = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            attempt++;
            TimeSpan wait;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var refresher = scope.ServiceProvider.GetRequiredService<RecipeRatingCacheRefresher>();
                var rated = await refresher.ReloadAsync(stoppingToken);
                if (loadedOnce)
                {
                    LogReloaded(logger, rated);
                }
                else
                {
                    LogLoaded(logger, rated, attempt);
                    loadedOnce = true;
                }

                attempt = 0;
                retryDelay = FirstRetryDelay;
                wait = RecipeRatingCache.ReloadInterval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed load must never stop the host; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex, attempt, retryDelay.TotalSeconds);
                wait = retryDelay;
                retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxRetryDelay.Ticks));
            }

            try
            {
                await Task.Delay(wait, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No IRecipeRatingStore is registered; recipe ratings stay empty")]
    private static partial void LogNoStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe rating cache loaded: {RatedRecipeCount} rated recipes (attempt {Attempt})")]
    private static partial void LogLoaded(ILogger logger, int ratedRecipeCount, int attempt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Recipe rating cache reloaded: {RatedRecipeCount} rated recipes")]
    private static partial void LogReloaded(ILogger logger, int ratedRecipeCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe rating cache load failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);
}
