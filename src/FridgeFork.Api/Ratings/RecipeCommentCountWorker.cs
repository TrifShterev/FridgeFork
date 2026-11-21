using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Comments;

namespace FridgeFork.Api.Ratings;

/// <summary>
/// Loads the <see cref="RecipeCommentCountCache"/> after start-up, then reloads it every
/// <see cref="RecipeCommentCountCache.ReloadInterval"/> (10 minutes): that picks up comments made on other replicas and
/// admin moderation. Like <see cref="RecipeRatingCacheWorker"/> it never blocks or crashes the host: a failed load is
/// logged and retried with back-off (2 s doubling to 60 s). Until the first load every card and recipe page shows 0
/// comments. When no <see cref="IRecipeCommentCountReader"/> is registered (before domain-data's <c>AddPersistence()</c>
/// provides it) it logs a warning once and stops.
/// </summary>
internal sealed partial class RecipeCommentCountWorker(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    RecipeCommentCountCache cache,
    TimeProvider timeProvider,
    ILogger<RecipeCommentCountWorker> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting before touching the database.
        await Task.Yield();

        if (!isService.IsService(typeof(IRecipeCommentCountReader)))
        {
            LogNoReader(logger);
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
                var refresher = new RecipeCommentCountRefresher(
                    scope.ServiceProvider.GetRequiredService<IRecipeCommentCountReader>(), cache);
                var counted = await refresher.ReloadAsync(stoppingToken);
                if (loadedOnce)
                {
                    LogReloaded(logger, counted);
                }
                else
                {
                    LogLoaded(logger, counted, attempt);
                    loadedOnce = true;
                }

                attempt = 0;
                retryDelay = FirstRetryDelay;
                wait = RecipeCommentCountCache.ReloadInterval;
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "No IRecipeCommentCountReader is registered; recipe comment counts stay 0")]
    private static partial void LogNoReader(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe comment counts loaded: {CommentedRecipeCount} recipes with comments (attempt {Attempt})")]
    private static partial void LogLoaded(ILogger logger, int commentedRecipeCount, int attempt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Recipe comment counts reloaded: {CommentedRecipeCount} recipes with comments")]
    private static partial void LogReloaded(ILogger logger, int commentedRecipeCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe comment count load failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);
}
