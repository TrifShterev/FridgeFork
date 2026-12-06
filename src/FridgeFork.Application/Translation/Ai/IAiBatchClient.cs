namespace FridgeFork.Application.Translation.Ai;

/// <summary>
/// The asynchronous (provider batch) counterpart of <see cref="IStructuredAiClient"/>: submit many structured
/// requests at once, come back later, and read the answers keyed by <c>CustomId</c>. Implementations live only in
/// <c>Infrastructure/Ai</c> (OpenRouter's batch API, and an in-memory fake that is the default).
/// <para>
/// A batch runs for minutes to hours, so the flow is resumable: the caller persists the batch id returned by
/// <see cref="SubmitAsync(IReadOnlyList{AiBatchRequestItem}, CancellationToken)"/>, and any later process can poll and collect with that id alone. Nothing in a result
/// is trusted: the caller parses and validates every answer exactly as for the synchronous path.
/// </para>
/// </summary>
public interface IAiBatchClient
{
    /// <summary>
    /// Submits all requests as one batch and returns the provider's batch id. Throws <see cref="AiClientException"/>
    /// on provider or transport failure, and <see cref="AiBudgetExceededException"/> when a configured budget is used up.
    /// A failed submit is never retried blindly, because the batch may have been stored, so a retry could be billed twice.
    /// </summary>
    Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits a batch for one AI feature (<c>AiFeatureKeys.BulkTranslate</c> or <c>BulkShopHints</c>), so the model, fallback and
    /// limits come from that feature's route. The default implementation forwards to the keyless overload, which the real
    /// and fake clients answer by choosing the feature from the requests' <see cref="AiTask"/>; they override this one.
    /// </summary>
    Task<string> SubmitAsync(string featureKey, IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default) =>
        SubmitAsync(requests, cancellationToken);

    /// <summary>Reads the batch state without its results.</summary>
    Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the answers of a batch whose state is <see cref="AiBatchState.Completed"/>. Throws
    /// <see cref="AiClientException"/> when the batch is not completed, has been deleted, or has expired at the provider.
    /// </summary>
    Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the stored requests and results at the provider. Only a finished batch can be deleted.</summary>
    Task DeleteAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>One request of a batch. <c>CustomId</c> is unique within the batch; results are matched on it.</summary>
public sealed record AiBatchRequestItem(string CustomId, AiJsonRequest Request);

/// <summary>Where a batch is. Anything but <see cref="Pending"/> is final.</summary>
public enum AiBatchState
{
    /// <summary>Validating, in progress or finalizing at the provider. Poll again later.</summary>
    Pending = 0,

    /// <summary>Finished. Some requests in it can still have failed: see the per-item errors.</summary>
    Completed = 1,

    /// <summary>A check failed or the provider rejected the batch. <c>Error</c> says why. Resubmit.</summary>
    Failed = 2,

    /// <summary>The provider did not finish within the completion window. Resubmit.</summary>
    Expired = 3,

    /// <summary>The provider cancelled the batch. Resubmit.</summary>
    Cancelled = 4,
}

/// <summary>The state of a batch.</summary>
public sealed record AiBatchStatus(string BatchId, AiBatchState State, int Total, int Completed, int Failed, string? Error)
{
    public bool IsFinal => State != AiBatchState.Pending;
}

/// <summary>
/// One request's outcome: exactly one of <c>Response</c> (the raw JSON answer, untrusted) and <c>Error</c>
/// (a provider error message) is set.
/// </summary>
public sealed record AiBatchItemResult(string CustomId, AiJsonResponse? Response, string? Error);

/// <summary>The answers of a completed batch, in no particular order, and the batch's total token usage.</summary>
public sealed record AiBatchResults(IReadOnlyList<AiBatchItemResult> Items, AiUsage Usage);
