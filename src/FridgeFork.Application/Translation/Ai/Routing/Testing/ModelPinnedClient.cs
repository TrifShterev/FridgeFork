using System.Collections.Concurrent;

namespace FridgeFork.Application.Translation.Ai.Routing.Testing;

/// <summary>
/// Wraps the real <see cref="IStructuredAiClient"/> so that EVERY request goes to one exact model, with no fallback
/// (<see cref="AiModelTier.Test"/> plus an <see cref="AiModelOverride"/>), whatever tier the calling service asks for. It adds
/// up the token usage and cost of the calls it carried, so the tester can report them.
/// </summary>
public sealed class ModelPinnedClient(IStructuredAiClient inner, AiModelOverride model, AiRouteModel priceModel) : IStructuredAiClient
{
    private readonly ConcurrentQueue<AiUsage> _usages = new();

    /// <summary>The usage of every call this client carried (cost estimated from the model's prices when the provider sent none).</summary>
    public AiUsage Usage => _usages.Aggregate(AiUsage.Zero, (total, next) => total + next);

    public async Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await inner.GenerateJsonAsync(request with { Tier = AiModelTier.Test, ModelOverride = model }, cancellationToken);
        var usage = response.Usage;
        if (usage.CostUsd is null && AiCostEstimator.Estimate(priceModel, usage) is { } estimate)
        {
            usage = usage with { CostUsd = estimate };
        }

        _usages.Enqueue(usage);
        return response with { Usage = usage };
    }
}

/// <summary>
/// A tiny <see cref="IAiBatchClient"/> that answers a batch at once by running each request synchronously through a client
/// (the pinned one). The model test uses it to run a batch feature's own planner, prompts and validators on the synchronous
/// path, because a real provider batch can take up to 24 hours. Batches live in memory only.
/// </summary>
public sealed class SyncBatchAdapter(IStructuredAiClient client) : IAiBatchClient
{
    private readonly ConcurrentDictionary<string, AiBatchResults> _batches = new(StringComparer.Ordinal);

    public async Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var items = new List<AiBatchItemResult>(requests.Count);
        var usage = AiUsage.Zero;
        foreach (var item in requests)
        {
            try
            {
                var response = await client.GenerateJsonAsync(item.Request, cancellationToken);
                items.Add(new AiBatchItemResult(item.CustomId, response, null));
                usage += response.Usage;
            }
            catch (AiClientException ex) when (ex is not AiFeatureUnavailableException && ex is not AiBudgetExceededException && !cancellationToken.IsCancellationRequested)
            {
                items.Add(new AiBatchItemResult(item.CustomId, null, ex.Message));
            }
        }

        var id = "test_" + Guid.NewGuid().ToString("N");
        _batches[id] = new AiBatchResults(items, usage);
        return id;
    }

    public Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default) =>
        Task.FromResult(
            _batches.TryGetValue(batchId, out var results)
                ? new AiBatchStatus(batchId, AiBatchState.Completed, results.Items.Count, results.Items.Count(i => i.Response is not null), results.Items.Count(i => i.Response is null), null)
                : new AiBatchStatus(batchId, AiBatchState.Failed, 0, 0, 0, "Unknown test batch."));

    public Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default) =>
        _batches.TryGetValue(batchId, out var results)
            ? Task.FromResult(results)
            : throw new AiClientException("Unknown test batch.");

    public Task DeleteAsync(string batchId, CancellationToken cancellationToken = default)
    {
        _batches.TryRemove(batchId, out _);
        return Task.CompletedTask;
    }
}
