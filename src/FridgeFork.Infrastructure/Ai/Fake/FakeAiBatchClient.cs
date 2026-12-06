using System.Collections.Concurrent;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// The default <see cref="IAiBatchClient"/>: offline and deterministic. A batch is answered at once, by
/// <see cref="FakeGeminiClient"/>, and finishes as <see cref="AiBatchState.Completed"/> on the first status read. Batches live
/// in memory only: after a restart an old id reads as Failed ("not found"), which tells the caller to resubmit, so a
/// dry run of the importer's translate step works end to end but cannot resume across runs.
/// </summary>
public sealed class FakeAiBatchClient(FakeGeminiClient inner) : IAiBatchClient
{
    private readonly ConcurrentDictionary<string, AiBatchResults> _batches = new(StringComparer.Ordinal);
    private int _fallbackBatchCount;

    /// <summary>
    /// The number of batches answered on the fallback model because the primary batch path was simulated as failing
    /// (<see cref="FakeGeminiClient.PrimaryFailure"/> is not None). For tests.
    /// </summary>
    public int FallbackBatchCount => Volatile.Read(ref _fallbackBatchCount);

    public Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return SubmitAsync(
            requests.Count > 0 ? AiFeatureCatalog.BatchFeatureForTask(requests[0].Request.Task) : AiFeatureKeys.BulkTranslate,
            requests,
            cancellationToken);
    }

    public async Task<string> SubmitAsync(string featureKey, IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            throw new ArgumentException("A batch needs at least one request.", nameof(requests));
        }

        var route = await inner.Routes.GetBatchRouteAsync(featureKey, cancellationToken);
        if (!route.IsAvailable)
        {
            await inner.Usage.RecordAsync(new AiCallRecord(
                DateTimeOffset.UtcNow, route.FeatureKey, AiExecutionMode.Batch, AiCallTier.Primary, route.Primary.Slug, null, AiCallOutcome.Disabled,
                null, 0, 0, 0, 0, 0m, false, 0, null, requests.Count, inner.Usage.Source));
            throw new AiFeatureUnavailableException(
                route.AiEnabled ? $"The AI feature '{route.FeatureKey}' is switched off." : "AI is switched off (the global AI kill switch).")
            {
                FeatureKey = route.AiEnabled ? route.FeatureKey : null,
            };
        }

        // A simulated primary failure takes the batch path down: every request is answered on the fallback model instead.
        var primaryFailed = route.Fallback is not null
            && inner.PrimaryFailure is FakePrimaryFailure.ProviderError or FakePrimaryFailure.InvalidOutput;
        if (primaryFailed)
        {
            Interlocked.Increment(ref _fallbackBatchCount);
        }

        var items = new List<AiBatchItemResult>(requests.Count);
        var usage = AiUsage.Zero;
        foreach (var item in requests)
        {
            var response = primaryFailed
                ? await inner.GenerateOnFallbackAsync(item.Request, route, cancellationToken)
                : await inner.GenerateOnBatchPrimaryAsync(item.Request, route, cancellationToken);
            items.Add(new AiBatchItemResult(item.CustomId, response, null));
            usage += response.Usage;
        }

        var id = "fake_" + Guid.NewGuid().ToString("N");
        _batches[id] = new AiBatchResults(items, usage);

        // Like the real client: one aggregated usage row for the batch (the fallback calls above recorded their own).
        if (!primaryFailed)
        {
            await inner.Usage.RecordBatchAsync(new AiBatchCompletionRecord(
                DateTimeOffset.UtcNow, route.FeatureKey, route.Primary.Slug, id, items.Count, 0, usage.InputTokens, usage.OutputTokens, 0, 0, 0m, false, inner.Usage.Source));
        }

        return id;
    }

    public Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return Task.FromResult(
            _batches.TryGetValue(batchId, out var results)
                ? new AiBatchStatus(batchId, AiBatchState.Completed, results.Items.Count, results.Items.Count, 0, null)
                : new AiBatchStatus(batchId, AiBatchState.Failed, 0, 0, 0, "The fake batch is unknown: fake batches live in memory only and do not survive a restart."));
    }

    public Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return _batches.TryGetValue(batchId, out var results)
            ? Task.FromResult(results)
            : throw new AiClientException($"The fake batch {batchId} is unknown.");
    }

    public Task DeleteAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        _batches.TryRemove(batchId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>The <see cref="IAiBatchClient"/> for providers that have no batch API (Gemini here). Every call fails clearly.</summary>
public sealed class UnavailableAiBatchClient : IAiBatchClient
{
    private const string Message = "The selected AI provider has no batch API. Use Ai:Provider=OpenRouter (real) or Fake (offline) for bulk translation.";

    public Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default) =>
        throw new AiClientException(Message);

    public Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default) =>
        throw new AiClientException(Message);

    public Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default) =>
        throw new AiClientException(Message);

    public Task DeleteAsync(string batchId, CancellationToken cancellationToken = default) =>
        throw new AiClientException(Message);
}
