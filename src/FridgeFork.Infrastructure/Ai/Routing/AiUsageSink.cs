using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Routing;

/// <summary>
/// Hands usage rows to <see cref="IAiUsageRecorder"/>. Best effort and optional:
/// <list type="bullet">
/// <item>It is a no-op when no recorder is registered (unit tests, the benchmark).</item>
/// <item>The recorder is resolved from a fresh scope per row, because the persistence implementation is scoped and the clients are singletons.</item>
/// <item>Any exception from the recorder is logged (type only) and swallowed, so recording can never break an AI call.</item>
/// </list>
/// </summary>
public sealed partial class AiUsageSink
{
    private readonly IServiceProvider? _services;
    private readonly Func<AiCallSource> _source;
    private readonly ILogger _logger;
    private int _hasRecorder = -1;

    public AiUsageSink(IServiceProvider services, IOptions<AiRoutingOptions> routing, ILogger<AiUsageSink> logger)
        : this(services, () => routing.Value.EffectiveSource, logger)
    {
    }

    private AiUsageSink(IServiceProvider? services, Func<AiCallSource> source, ILogger logger)
    {
        _services = services;
        _source = source;
        _logger = logger;
    }

    /// <summary>A sink that records nothing (the default of a client built without DI).</summary>
    public static AiUsageSink None { get; } = new(null, () => AiCallSource.Api, NullLogger.Instance);

    /// <summary>Where this host's calls come from (the API or the importer).</summary>
    public AiCallSource Source => _source();

    public async Task RecordAsync(AiCallRecord record)
    {
        await TryAsync(static (recorder, row, ct) => recorder.RecordAsync(row, ct), record);
    }

    public async Task RecordBatchAsync(AiBatchCompletionRecord record)
    {
        await TryAsync(static (recorder, row, ct) => recorder.RecordBatchCompletionAsync(row, ct), record);
    }

    /// <summary>Maps a failed call to the outcome stored in the log.</summary>
    public static AiCallOutcome OutcomeOf(AiClientException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            AiFeatureUnavailableException => AiCallOutcome.Disabled,
            AiBudgetExceededException => AiCallOutcome.Budget,
            _ when exception.StatusCode is not null => AiCallOutcome.HttpError,
            _ when IsTimeout(exception) => AiCallOutcome.Timeout,
            _ => AiCallOutcome.TransportError,
        };
    }

    /// <summary>Maps a completed answer to the outcome stored in the log (Success unless it was cut off, blocked or unusable).</summary>
    public static AiCallOutcome OutcomeOf(AiJsonResponse response, AiSchema schema)
    {
        ArgumentNullException.ThrowIfNull(response);
        return response.FinishReason switch
        {
            AiFinishReason.Truncated => AiCallOutcome.Truncated,
            AiFinishReason.Blocked => AiCallOutcome.Blocked,
            _ => AiModelFallback.Problem(response, schema) is null ? AiCallOutcome.Success : AiCallOutcome.SchemaInvalid,
        };
    }

    private static bool IsTimeout(AiClientException exception) =>
        exception.InnerException?.GetType().Name == "TimeoutRejectedException"
        || exception.Message.Contains("time budget", StringComparison.OrdinalIgnoreCase);

    private async Task TryAsync<TRow>(Func<IAiUsageRecorder, TRow, CancellationToken, Task> write, TRow row)
    {
        if (_services is null || Volatile.Read(ref _hasRecorder) == 0)
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _hasRecorder) < 0)
            {
                var isService = _services.GetService<IServiceProviderIsService>();
                Volatile.Write(ref _hasRecorder, isService is null || isService.IsService(typeof(IAiUsageRecorder)) ? 1 : 0);
                if (_hasRecorder == 0)
                {
                    return;
                }
            }

            var scopeFactory = _services.GetService<IServiceScopeFactory>();
            if (scopeFactory is null)
            {
                return;
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<IAiUsageRecorder>() is { } recorder)
            {
                await write(recorder, row, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            LogRecordFailed(_logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recording AI usage failed ({ExceptionType}); the AI call is not affected")]
    private static partial void LogRecordFailed(ILogger logger, string exceptionType);
}
