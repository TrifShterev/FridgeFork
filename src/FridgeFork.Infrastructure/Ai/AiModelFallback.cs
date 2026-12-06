using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Ai;

/// <summary>
/// The one-shot model fallback shared by the OpenRouter clients and the fake. A task is sent on the primary model. When
/// that fails, it is sent once more, unchanged, on the fallback model, and a warning names the task and the reason.
/// <list type="bullet">
/// <item>The primary fails when the call throws <see cref="AiClientException"/> after the normal retries, or when a
/// completed answer fails the response schema or its length bounds (<see cref="AiSchemaValidator"/>).</item>
/// <item>No fallback for a disabled feature or the kill switch (<see cref="AiFeatureUnavailableException"/>), for a used-up budget, for a bad key (401) or for no credits (402), because the fallback model would
/// fail the same way, or for a truncated or blocked answer, which the caller handles.</item>
/// <item>Skipped when the fallback is not set or equals the primary model.</item>
/// <item>The fallback's answer is returned as it is (flagged <see cref="AiJsonResponse.FromFallback"/>): when it is bad too,
/// the caller reports the item as failed.</item>
/// </list>
/// </summary>
public static partial class AiModelFallback
{
    /// <summary>Runs <paramref name="send"/> on <paramref name="primaryModel"/>, then once on <paramref name="fallbackModel"/> if needed.</summary>
    public static async Task<AiJsonResponse> RunAsync(
        ILogger logger,
        AiTask task,
        string primaryModel,
        string? fallbackModel,
        AiSchema schema,
        Func<string, CancellationToken, Task<AiJsonResponse>> send,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(send);

        if (!HasFallback(primaryModel, fallbackModel))
        {
            return await send(primaryModel, cancellationToken);
        }

        AiJsonResponse response;
        try
        {
            response = await send(primaryModel, cancellationToken);
        }
        catch (AiClientException ex) when (ShouldFallBack(ex) && !cancellationToken.IsCancellationRequested)
        {
            LogFallback(logger, task, primaryModel, fallbackModel!, Describe(ex));
            return (await send(fallbackModel!, cancellationToken)) with { FromFallback = true };
        }

        var problem = Problem(response, schema);
        if (problem is null)
        {
            return response;
        }

        LogFallback(logger, task, primaryModel, fallbackModel!, problem);
        return (await send(fallbackModel!, cancellationToken)) with { FromFallback = true };
    }

    /// <summary>True when there is a different model to fall back to.</summary>
    public static bool HasFallback(string primaryModel, string? fallbackModel) =>
        !string.IsNullOrWhiteSpace(fallbackModel)
        && !string.Equals(primaryModel, fallbackModel, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What is wrong with an answer that arrived, or null when it is fine (or is a truncated or blocked answer, which the
    /// caller deals with itself).
    /// </summary>
    public static string? Problem(AiJsonResponse response, AiSchema schema)
    {
        ArgumentNullException.ThrowIfNull(response);
        switch (response.FinishReason)
        {
            case AiFinishReason.Truncated:
            case AiFinishReason.Blocked:
                return null;
            case AiFinishReason.Other when string.IsNullOrWhiteSpace(response.Json):
                return "the model stopped without an answer";
            default:
                var error = AiSchemaValidator.Validate(response.Json, schema);
                return error is null ? null : "the answer failed validation: " + error;
        }
    }

    /// <summary>True for a provider failure that another model could fix. Budget, bad key and no credits are not.</summary>
    public static bool ShouldFallBack(AiClientException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is not (AiBudgetExceededException or AiFeatureUnavailableException) && exception.StatusCode is not (401 or 402);
    }

    private static string Describe(AiClientException exception) =>
        exception.StatusCode is { } code ? $"provider error HTTP {code}: {exception.Message}" : $"provider error: {exception.Message}";

    [LoggerMessage(Level = LogLevel.Warning, Message = "AI task {Task} failed on primary model {PrimaryModel}; retrying once on fallback model {FallbackModel}. Reason: {Reason}")]
    private static partial void LogFallback(ILogger logger, AiTask task, string primaryModel, string fallbackModel, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AI batch {Operation} failed on model {PrimaryModel}; running the {RequestCount} requests one by one on fallback model {FallbackModel}. Reason: {Reason}")]
    internal static partial void LogBatchFallback(ILogger logger, string operation, string primaryModel, string fallbackModel, int requestCount, string reason);
}
