using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Application.Translation;

/// <summary>
/// Bulk translation through the provider's batch API (the importer's <c>translate</c> verb): cheap, slow, and
/// resumable across process runs. It sits beside <see cref="ITranslationService"/>, whose synchronous contract
/// is unchanged and is still the path for single user and web recipes.
/// <para>
/// Flow: <c>Submit*</c> sends everything and returns a ticket; the caller persists <c>BatchId</c> together with
/// the keys it covers. Any later run calls <c>Poll*</c> with that id and <b>the same request</b> (same source texts,
/// same item order, same targets): while the batch is pending, <c>Result</c> is null; once it has completed,
/// <c>Result</c> holds the validated translations and the failures to retry. When the final state is Failed,
/// Expired or Cancelled, <c>Result</c> stays null and the caller resubmits. Call <see cref="DeleteBatchAsync"/> after
/// the results are stored.
/// </para>
/// Requests are built per recipe and target (recipes), or in fixed chunks of
/// <see cref="BatchTranslationLimits.ProductChunkSize"/> (products), so a bad answer fails only its own items.
/// Every answer is validated with the same strict rules as the synchronous path.
/// Batch-level mistakes throw <c>FluentValidation.ValidationException</c>. Provider failures throw
/// <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IBatchTranslationService
{
    Task<BatchTranslationTicket> SubmitRecipesAsync(
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<TranslatedRecipe>> PollRecipesAsync(
        string batchId,
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitProductsAsync(
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<TranslatedProduct>> PollProductsAsync(
        string batchId,
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>Size limits for one batch submission.</summary>
public static class BatchTranslationLimits
{
    public const int MaxRecipesPerBatch = 500;

    public const int MaxProductsPerBatch = 2_000;

    /// <summary>Products are sent in fixed-size chunks, one provider request per chunk and target.</summary>
    public const int ProductChunkSize = 50;
}

/// <summary>
/// The result of a submit. <c>BatchId</c> is what the caller persists; it is null when nothing was sent (every item was
/// rejected as input). <c>Rejected</c> lists items that broke an input rule: they were never sent and are not worth
/// retrying unchanged.
/// </summary>
public sealed record BatchTranslationTicket(string? BatchId, int RequestCount, IReadOnlyList<AiItemFailure> Rejected)
{
    public bool NothingSent => BatchId is null;
}

/// <summary>
/// The result of a poll. <c>Status</c> is the batch state. <c>Result</c> is set only when the state is Completed; it
/// then includes the input-rejected items too, so one poll gives the complete picture.
/// </summary>
public sealed record BatchTranslationPoll<T>(Ai.AiBatchStatus Status, AiBatchResult<T>? Result);
