using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Infrastructure.Auth;

namespace FridgeFork.Api.Catalogue;

/// <summary>
/// Loads the three in-memory caches <b>once</b> after start-up: the <see cref="CatalogueIndex"/>, the
/// <see cref="RecipeRatingCache"/> and the <see cref="RecipeCommentCountCache"/>. Nothing reloads them on a timer, so an idle
/// API makes no database call; every later change updates the caches itself (see the caches' summaries and
/// <c>RecipeTotalsReloader</c>).
/// <list type="bullet">
/// <item>It never blocks or crashes the host. The three loads run side by side, and each retries on its own with back-off
/// (2 s doubling to 60 s) until it succeeds, so one failure does not hold up the others.</item>
/// <item>Until the catalogue index is loaded <c>/health</c> reports Degraded, <c>/health/ready</c> answers 503 and the
/// catalogue endpoints answer 503 <c>catalogue-not-ready</c>. Until the other two are loaded, cards show no rating badge and
/// zero comments.</item>
/// <item>A cache whose port is not registered (a test host without persistence) is skipped with one warning.</item>
/// <item>When the index is loaded it signals the nutrition recalculation, which then drains its queue once.</item>
/// <item>It does nothing inside the build-time OpenAPI generator, which starts the host without a database.</item>
/// </list>
/// </summary>
internal sealed partial class StartupWarmup(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    CatalogueIndex index,
    NutritionRecalcSignal nutrition,
    TimeProvider timeProvider,
    ILogger<StartupWarmup> logger) : BackgroundService
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (AuthStartupCheck.IsOpenApiGeneration)
        {
            return;
        }

        // Let the host finish starting before touching the database.
        await Task.Yield();

        await Task.WhenAll(
            LoadCatalogueAsync(stoppingToken),
            LoadAsync<IRecipeRatingStore>(
                "recipe ratings",
                static (services, ct) => services.GetRequiredService<RecipeRatingCacheRefresher>().ReloadAsync(ct),
                static () => false,
                stoppingToken),
            LoadAsync<IRecipeCommentCountReader>(
                "recipe comment counts",
                static (services, ct) => new RecipeCommentCountRefresher(
                    services.GetRequiredService<IRecipeCommentCountReader>(),
                    services.GetRequiredService<RecipeCommentCountCache>()).ReloadAsync(ct),
                static () => false,
                stoppingToken));
    }

    private async Task LoadCatalogueAsync(CancellationToken stoppingToken)
    {
        // The index may also become ready another way (POST /admin/catalogue/reload during an outage): then stop trying.
        await LoadAsync<ICatalogueReader>(
            "catalogue index",
            static (services, ct) => services.GetRequiredService<CatalogueIndexRefresher>().ReloadAsync(ct),
            () => index.IsReady,
            stoppingToken);
        if (index.IsReady)
        {
            // Recipes that went stale while the API was down, a new calculator version, recipes without a row.
            nutrition.Set();
        }
    }

    private async Task LoadAsync<TPort>(
        string cache, Func<IServiceProvider, CancellationToken, Task<int>> load, Func<bool> isLoaded, CancellationToken stoppingToken)
    {
        if (!isService.IsService(typeof(TPort)))
        {
            LogNoPort(logger, typeof(TPort).Name, cache);
            return;
        }

        var delay = FirstDelay;
        for (var attempt = 1; !stoppingToken.IsCancellationRequested && !isLoaded(); attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var recipes = await load(scope.ServiceProvider, stoppingToken);
                LogLoaded(logger, cache, recipes, attempt);
                return;
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed load must never stop the host; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex, cache, attempt, delay.TotalSeconds);
            }

            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxDelay.Ticks));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No {Port} is registered; the in-memory {Cache} stays empty")]
    private static partial void LogNoPort(ILogger logger, string port, string cache);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded the in-memory {Cache}: {RecipeCount} recipes (attempt {Attempt})")]
    private static partial void LogLoaded(ILogger logger, string cache, int recipeCount, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the in-memory {Cache} failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogFailed(ILogger logger, Exception exception, string cache, int attempt, double delaySeconds);
}
