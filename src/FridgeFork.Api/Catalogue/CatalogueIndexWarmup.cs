using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions.Local;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FridgeFork.Api.Catalogue;

/// <summary>
/// Loads the <see cref="CatalogueIndex"/> after start-up. It never blocks or crashes the host: when the database is
/// unreachable it logs and retries with back-off (2 s doubling to 60 s) until the first load succeeds. Until then
/// <c>/health</c> reports Degraded, <c>/health/ready</c> answers 503, and the catalogue endpoints answer 503
/// <c>catalogue-not-ready</c>. When no <see cref="ICatalogueReader"/> is registered (before domain-data's
/// <c>AddPersistence()</c> provides it) it logs a warning once and stops.
/// </summary>
internal sealed partial class CatalogueIndexWarmup(
    IServiceScopeFactory scopes,
    IServiceProviderIsService isService,
    CatalogueIndex index,
    TimeProvider timeProvider,
    ILogger<CatalogueIndexWarmup> logger) : BackgroundService
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting before touching the database.
        await Task.Yield();

        if (!isService.IsService(typeof(ICatalogueReader)))
        {
            LogNoReader(logger);
            return;
        }

        var delay = FirstDelay;
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested && !index.IsReady)
        {
            attempt++;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var refresher = scope.ServiceProvider.GetRequiredService<CatalogueIndexRefresher>();
                var recipes = await refresher.ReloadAsync(stoppingToken);
                LogLoaded(logger, recipes, index.Current.Products.Count, attempt);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed load must never stop the host; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex, attempt, delay.TotalSeconds);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "No ICatalogueReader is registered; the catalogue index stays empty and catalogue endpoints answer 503")]
    private static partial void LogNoReader(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalogue index loaded: {RecipeCount} listed recipes, {ProductCount} products (attempt {Attempt})")]
    private static partial void LogLoaded(ILogger logger, int recipeCount, int productCount, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catalogue index load failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);
}

/// <summary>Degraded until the catalogue index has loaded (tagged <c>ready</c>).</summary>
internal sealed class CatalogueIndexHealthCheck(CatalogueIndex index) : IHealthCheck
{
    public const string Name = "catalogue-index";
    public const string ReadyTag = "ready";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var snapshot = index.Snapshot;
        return Task.FromResult(snapshot is null
            ? HealthCheckResult.Degraded("The catalogue index is not loaded yet.")
            : HealthCheckResult.Healthy($"{snapshot.Recipes.Count} listed recipes."));
    }
}
