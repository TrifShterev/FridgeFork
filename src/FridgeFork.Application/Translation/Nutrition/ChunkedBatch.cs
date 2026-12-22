using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>One provider-batch request: its custom id, the items it carries and the model request.</summary>
internal sealed record ChunkedBatchUnit<TItem>(string CustomId, IReadOnlyList<TItem> Items, AiJsonRequest Request);

/// <summary>The requests of one submission, plus the items that were rejected as input (never sent).</summary>
internal sealed record ChunkedBatchPlan<TItem>(IReadOnlyList<ChunkedBatchUnit<TItem>> Units, IReadOnlyList<AiItemFailure> Rejected);

/// <summary>
/// The resumable batch flow shared by the nutrition drafters (the same flow as the allergen drafter): the plan is rebuilt from the
/// request on every call, so a later process polls with the batch id alone. Custom ids are <c>{prefix}:{chunk}:{fingerprint}</c>, the
/// fingerprint hashing the chunk's keys.
/// </summary>
internal static class ChunkedBatch
{
    public static ChunkedBatchPlan<TItem> Plan<TItem>(
        string prefix,
        IReadOnlyList<TItem> accepted,
        IReadOnlyList<AiItemFailure> rejected,
        int chunkSize,
        Func<TItem, string> keyOf,
        Func<IReadOnlyList<TItem>, AiJsonRequest> buildRequest)
    {
        var units = accepted
            .Chunk(chunkSize)
            .Select((chunk, index) => new ChunkedBatchUnit<TItem>(
                $"{prefix}:{index}:{Fingerprint(chunk.Select(keyOf))}",
                chunk,
                buildRequest(chunk)))
            .ToArray();
        return new ChunkedBatchPlan<TItem>(units, rejected);
    }

    public static async Task<BatchTranslationTicket> SubmitAsync<TItem>(
        IAiBatchClient client,
        string featureKey,
        ChunkedBatchPlan<TItem> plan,
        CancellationToken cancellationToken)
    {
        if (plan.Units.Count == 0)
        {
            return new BatchTranslationTicket(null, 0, plan.Rejected);
        }

        var batchId = await client.SubmitAsync(
            featureKey,
            plan.Units.Select(unit => new AiBatchRequestItem(unit.CustomId, unit.Request)).ToArray(),
            cancellationToken);
        return new BatchTranslationTicket(batchId, plan.Units.Count, plan.Rejected);
    }

    public static async Task<BatchTranslationPoll<TResult>> PollAsync<TItem, TOutput, TResult>(
        IAiBatchClient client,
        string batchId,
        ChunkedBatchPlan<TItem> plan,
        Func<TItem, string> keyOf,
        Func<IReadOnlyList<TItem>, TOutput, AiBatchResult<TResult>> validate,
        CancellationToken cancellationToken)
        where TOutput : class
    {
        var status = await client.GetStatusAsync(batchId, cancellationToken);
        if (status.State != AiBatchState.Completed)
        {
            return new BatchTranslationPoll<TResult>(status, null);
        }

        var results = await client.GetResultsAsync(batchId, cancellationToken);
        var byId = new Dictionary<string, AiBatchItemResult>(StringComparer.Ordinal);
        foreach (var item in results.Items)
        {
            byId.TryAdd(item.CustomId, item);
        }

        var accepted = new List<TResult>();
        var failures = new List<AiItemFailure>(plan.Rejected);
        foreach (var unit in plan.Units)
        {
            if (!byId.TryGetValue(unit.CustomId, out var result))
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.MissingFromOutput, "The batch has no result for this request."));
                continue;
            }

            if (result.Response is not { } response)
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, result.Error ?? "The provider returned an error for this request."));
                continue;
            }

            switch (response.FinishReason)
            {
                case AiFinishReason.Completed:
                    break;
                case AiFinishReason.Truncated:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Truncated, "The answer was cut off at the output-token limit."));
                    continue;
                case AiFinishReason.Blocked:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Blocked, "The provider blocked the prompt or the answer."));
                    continue;
                default:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, "The model stopped without a complete answer."));
                    continue;
            }

            if (!AiJson.TryDeserialize<TOutput>(response.Json, out var output, out var error))
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, error));
                continue;
            }

            var validated = validate(unit.Items, output);
            accepted.AddRange(validated.Items);
            failures.AddRange(validated.Failures);
        }

        return new BatchTranslationPoll<TResult>(status, new AiBatchResult<TResult>(accepted, failures, results.Usage));
    }

    private static IEnumerable<AiItemFailure> FailAll<TItem>(ChunkedBatchUnit<TItem> unit, Func<TItem, string> keyOf, AiFailureReason reason, string detail) =>
        unit.Items.Select(item => new AiItemFailure(keyOf(item), null, reason, detail));

    private static string Fingerprint(IEnumerable<string> keys)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys)));
        return Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }
}
