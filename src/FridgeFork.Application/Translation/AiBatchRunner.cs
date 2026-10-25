using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation;

/// <summary>
/// Sends one batch, then parses and validates the answer. When the model is cut off at its output-token limit, the
/// batch is halved and each half retried, up to <see cref="MaxSplitDepth"/> levels deep. A Blocked or Other finish,
/// or an answer that does not parse, fails every item of that chunk; the importer retries those items on a later run.
/// </summary>
internal static class AiBatchRunner
{
    public const int MaxSplitDepth = 6;

    public static Task<AiBatchResult<TResult>> RunAsync<TItem, TOutput, TResult>(
        IStructuredAiClient client,
        IReadOnlyList<TItem> items,
        Func<TItem, string> keyOf,
        TranslationLanguage? language,
        Func<IReadOnlyList<TItem>, AiJsonRequest> buildRequest,
        Func<IReadOnlyList<TItem>, TOutput, AiBatchResult<TResult>> validate,
        CancellationToken cancellationToken)
        where TOutput : class =>
        RunChunkAsync(client, items, keyOf, language, buildRequest, validate, depth: 0, cancellationToken);

    private static async Task<AiBatchResult<TResult>> RunChunkAsync<TItem, TOutput, TResult>(
        IStructuredAiClient client,
        IReadOnlyList<TItem> items,
        Func<TItem, string> keyOf,
        TranslationLanguage? language,
        Func<IReadOnlyList<TItem>, AiJsonRequest> buildRequest,
        Func<IReadOnlyList<TItem>, TOutput, AiBatchResult<TResult>> validate,
        int depth,
        CancellationToken cancellationToken)
        where TOutput : class
    {
        var response = await client.GenerateJsonAsync(buildRequest(items), cancellationToken);

        if (response.FinishReason == AiFinishReason.Truncated && items.Count > 1 && depth < MaxSplitDepth)
        {
            var half = items.Count / 2;
            var first = await RunChunkAsync(client, items.Take(half).ToArray(), keyOf, language, buildRequest, validate, depth + 1, cancellationToken);
            var second = await RunChunkAsync(client, items.Skip(half).ToArray(), keyOf, language, buildRequest, validate, depth + 1, cancellationToken);
            return new AiBatchResult<TResult>(
                [.. first.Items, .. second.Items],
                [.. first.Failures, .. second.Failures],
                response.Usage + first.Usage + second.Usage);
        }

        switch (response.FinishReason)
        {
            case AiFinishReason.Completed:
                break;
            case AiFinishReason.Truncated:
                return FailAll<TItem, TResult>(items, keyOf, language, AiFailureReason.Truncated, "The answer was cut off at the output-token limit.", response.Usage);
            case AiFinishReason.Blocked:
                return FailAll<TItem, TResult>(items, keyOf, language, AiFailureReason.Blocked, "The provider blocked the prompt or the answer.", response.Usage);
            default:
                return FailAll<TItem, TResult>(items, keyOf, language, AiFailureReason.Unparseable, "The model stopped without a complete answer.", response.Usage);
        }

        if (!AiJson.TryDeserialize<TOutput>(response.Json, out var output, out var error))
        {
            return FailAll<TItem, TResult>(items, keyOf, language, AiFailureReason.Unparseable, error, response.Usage);
        }

        var validated = validate(items, output);
        return validated with { Usage = validated.Usage + response.Usage };
    }

    public static AiBatchResult<TResult> FailAll<TItem, TResult>(
        IEnumerable<TItem> items,
        Func<TItem, string> keyOf,
        TranslationLanguage? language,
        AiFailureReason reason,
        string detail,
        AiUsage usage) =>
        new([], items.Select(item => new AiItemFailure(keyOf(item), language, reason, detail)).ToArray(), usage);
}
