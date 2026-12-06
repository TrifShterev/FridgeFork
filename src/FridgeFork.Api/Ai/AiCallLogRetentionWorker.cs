using FridgeFork.Application.Admin.Ai;

namespace FridgeFork.Api.Ai;

/// <summary>
/// The daily AI usage-log retention job: once a day (first run <see cref="InitialDelay"/> after start-up) it deletes
/// <c>AiCallLogs</c> rows older than 400 days through <see cref="PurgeAiCallLogsHandler"/>, in bounded batches. The rows hold
/// no personal data; the limit keeps the table small. A failed run is logged and retried the next day; the job never stops
/// the API. Makes no database call during start-up (build-time OpenAPI generation runs without a database).
/// </summary>
internal sealed partial class AiCallLogRetentionWorker(
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    ILogger<AiCallLogRetentionWorker> logger) : BackgroundService
{
    /// <summary>Delay before the first run, so start-up stays light.</summary>
    public static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(15);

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

    /// <summary>One purge. Returns the number of rows deleted, null when no retention store is registered, or -1 when the run failed.</summary>
    internal async Task<int?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<PurgeAiCallLogsHandler>();
            var deleted = await handler.HandleAsync(cancellationToken);
            if (deleted is { } count)
            {
                LogPurged(logger, count);
            }
            else
            {
                LogSkipped(logger);
            }

            return deleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPurgeFailed(logger, ex.GetType().Name);
            return -1;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI usage-log retention: {Deleted} rows older than 400 days deleted")]
    private static partial void LogPurged(ILogger logger, int deleted);

    [LoggerMessage(Level = LogLevel.Debug, Message = "AI usage-log retention skipped: no IAiCallLogRetention is registered")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AI usage-log retention run failed ({ExceptionType}); retrying tomorrow")]
    private static partial void LogPurgeFailed(ILogger logger, string exceptionType);
}
