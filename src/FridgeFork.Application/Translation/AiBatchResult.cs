namespace FridgeFork.Application.Translation;

/// <summary>
/// The outcome of one AI batch call (translation or classification). Items that passed validation are in
/// <see cref="Items"/>; everything else is in <see cref="Failures"/>, so a caller (the importer) can store the
/// good part and retry the rest later. Nothing in a result is trusted markup: store and render it as plain text.
/// </summary>
public sealed record AiBatchResult<T>(IReadOnlyList<T> Items, IReadOnlyList<AiItemFailure> Failures, AiUsage Usage)
{
    /// <summary>True when every requested item (and every target language) succeeded.</summary>
    public bool IsComplete => Failures.Count == 0;
}

/// <summary>One item (and, for translations, one target language) that was not accepted.</summary>
/// <remarks><c>Language</c> is null for classifications.</remarks>
public sealed record AiItemFailure(string Key, TranslationLanguage? Language, AiFailureReason Reason, string Detail);

/// <summary>Why an item was not accepted. Every reason except <see cref="InputRejected"/> is worth a retry.</summary>
public enum AiFailureReason
{
    /// <summary>The source item broke an input rule (length, empty field, control characters). It was never sent.</summary>
    InputRejected = 0,

    /// <summary>The model hit its output-token limit even after the batch was split down to one item.</summary>
    Truncated = 1,

    /// <summary>The provider blocked the prompt or the answer (safety, recitation, ...).</summary>
    Blocked = 2,

    /// <summary>The answer was not JSON, or did not match the response schema.</summary>
    Unparseable = 3,

    /// <summary>The answer had no entry for this key.</summary>
    MissingFromOutput = 4,

    /// <summary>The answer had more than one entry for this key.</summary>
    DuplicateInOutput = 5,

    /// <summary>The entry broke an output rule (length, item count, empty field, vocabulary, ...).</summary>
    InvalidOutput = 6,
}

/// <summary>
/// Token usage for one or more model calls. <c>OutputTokens</c> includes thinking tokens, which are billed as output.
/// The fake client reports estimates (characters / 4).
/// </summary>
public sealed record AiUsage(int Calls, long InputTokens, long OutputTokens, decimal? CostUsd = null)
{
    public static AiUsage Zero { get; } = new(0, 0, 0);

    public AiUsage Add(AiUsage other)
    {
        ArgumentNullException.ThrowIfNull(other);
        decimal? cost = CostUsd is null && other.CostUsd is null ? null : (CostUsd ?? 0m) + (other.CostUsd ?? 0m);
        return new AiUsage(Calls + other.Calls, InputTokens + other.InputTokens, OutputTokens + other.OutputTokens, cost);
    }

    public static AiUsage operator +(AiUsage left, AiUsage right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Add(right);
    }
}
