using FridgeFork.Application.MyFridge.Scans;

namespace FridgeFork.Api.Scans;

/// <summary>
/// The daily SnapMyFridge retention job: once a day (first run <see cref="InitialDelay"/> after start-up) it deletes scan
/// history older than <c>SnapFridge:HistoryRetentionDays</c> (default 90) through <see cref="PurgeScanHistoryHandler"/>.
/// Fridge items are never touched. A failed run is logged and retried the next day; the job never stops the API. Makes no
/// database call during start-up (build-time OpenAPI generation runs without a database).
/// </summary>
internal sealed partial class FridgeScanRetentionWorker(
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    ILogger<FridgeScanRetentionWorker> logger) : BackgroundService
{
    /// <summary>Delay before the first run, so start-up stays light.</summary>
    public static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(10);

    /// <summary>Time between runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, timeProvider, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One purge. Returns the number of scans deleted, or -1 when the run failed.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<PurgeScanHistoryHandler>();
            var deleted = await handler.HandleAsync(cancellationToken);
            LogPurged(logger, deleted);
            return deleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Includes the store not being registered yet (InvalidOperationException from DI).
            LogPurgeFailed(logger, ex.GetType().Name);
            return -1;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SnapMyFridge retention: {Deleted} old scans deleted")]
    private static partial void LogPurged(ILogger logger, int deleted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SnapMyFridge retention run failed ({ExceptionType}); retrying tomorrow")]
    private static partial void LogPurgeFailed(ILogger logger, string exceptionType);
}
