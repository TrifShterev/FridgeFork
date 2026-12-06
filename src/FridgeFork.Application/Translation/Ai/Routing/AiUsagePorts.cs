using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>One AI provider call as recorded in <c>AiCallLogs</c>. No user id and no prompt or response content.</summary>
public sealed record AiCallRecord(
    DateTimeOffset CreatedAt,
    string FeatureKey,
    AiExecutionMode Mode,
    AiCallTier Tier,
    string RequestedModel,
    string? ServedModel,
    AiCallOutcome Outcome,
    int? HttpStatus,
    int PromptTokens,
    int CompletionTokens,
    int ReasoningTokens,
    int CachedTokens,
    decimal CostUsd,
    bool CostEstimated,
    int LatencyMs,
    string? BatchId,
    int ItemCount,
    AiCallSource Source);

/// <summary>The totals of a finished batch, recorded once when its results are read (one aggregated row).</summary>
public sealed record AiBatchCompletionRecord(
    DateTimeOffset CreatedAt,
    string FeatureKey,
    string RequestedModel,
    string BatchId,
    int ItemCount,
    int FailedItems,
    long PromptTokens,
    long CompletionTokens,
    long ReasoningTokens,
    long CachedTokens,
    decimal CostUsd,
    bool CostEstimated,
    AiCallSource Source);

/// <summary>
/// Writes usage rows. Best effort: the clients log and swallow any exception from it, so an implementation may throw.
/// Implemented by domain-data; optional (a no-op when not registered).
/// </summary>
public interface IAiUsageRecorder
{
    Task RecordAsync(AiCallRecord record, CancellationToken cancellationToken = default);

    /// <summary>Writes one row with Mode Batch, Tier Primary, <c>ItemCount</c> = items, Outcome Success (or HttpError when every item failed).</summary>
    Task RecordBatchCompletionAsync(AiBatchCompletionRecord record, CancellationToken cancellationToken = default);
}

public enum AiUsageGroupBy
{
    Day = 0,
    Feature = 1,
    Model = 2,
}

/// <summary>A usage query. <c>From</c> is inclusive and <c>To</c> exclusive (UTC). Day buckets are UTC days. <c>Model</c> filters on the requested slug.</summary>
public sealed record AiUsageQuery(
    DateTimeOffset From,
    DateTimeOffset To,
    string? FeatureKey,
    string? Model,
    AiUsageGroupBy GroupBy);

/// <summary>
/// One aggregate row. <c>Key</c> is the day (<c>yyyy-MM-dd</c>), the feature key or the requested model slug.
/// <c>Calls</c> counts rows, <c>Items</c> sums <c>ItemCount</c>. <c>Errors</c> counts rows whose outcome is not Success.
/// <c>Fallbacks</c> counts rows with tier Fallback. Latency percentiles are over the rows' <c>LatencyMs</c> (null with no rows).
/// Test-tier rows are included in every aggregate (test runs cost money too).
/// </summary>
public sealed record AiUsageRow(
    string Key,
    long Calls,
    long Items,
    long PromptTokens,
    long CompletionTokens,
    long ReasoningTokens,
    long CachedTokens,
    decimal CostUsd,
    long Errors,
    IReadOnlyDictionary<AiCallOutcome, long> ErrorsByOutcome,
    long Fallbacks,
    int? P50LatencyMs,
    int? P95LatencyMs);

public sealed record AiUsageReport(AiUsageQuery Query, IReadOnlyList<AiUsageRow> Rows, AiUsageRow Totals);

/// <summary>One recent failed call, for the admin error list (no content).</summary>
public sealed record AiErrorEntry(
    DateTimeOffset CreatedAt,
    string FeatureKey,
    AiCallTier Tier,
    string RequestedModel,
    AiCallOutcome Outcome,
    int? HttpStatus,
    int LatencyMs,
    AiCallSource Source);

/// <summary>Reads usage aggregates. Implemented by domain-data (EF, no per-row loading beyond the percentile inputs).</summary>
public interface IAiUsageReader
{
    /// <summary>Aggregates <c>AiCallLogs</c> for the range, grouped by day, feature or model. Totals cover all groups.</summary>
    Task<AiUsageReport> GetUsageAsync(AiUsageQuery query, CancellationToken cancellationToken = default);

    /// <summary>Totals from the first day of <c>now</c>'s UTC month up to <c>now</c> (calls, items, tokens, cost, errors).</summary>
    Task<AiUsageRow> GetMonthToDateAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>The most recent failed calls in the range, newest first, at most <c>take</c>.</summary>
    Task<IReadOnlyList<AiErrorEntry>> GetErrorsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        string? featureKey,
        string? model,
        int take,
        CancellationToken cancellationToken = default);
}

/// <summary>Stores the results of "test this model for this feature" runs. Implemented by domain-data.</summary>
public interface IAiModelTestStore
{
    Task AddAsync(AiModelTestRun run, CancellationToken cancellationToken = default);

    /// <summary>The newest run with <c>Passed</c> for (model, feature) created at or after <c>since</c>, or null.</summary>
    Task<AiModelTestRun?> GetLatestPassingAsync(Guid modelId, string featureKey, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>The model's runs, newest first, at most <c>take</c>.</summary>
    Task<IReadOnlyList<AiModelTestRun>> ListForModelAsync(Guid modelId, int take, CancellationToken cancellationToken = default);
}
