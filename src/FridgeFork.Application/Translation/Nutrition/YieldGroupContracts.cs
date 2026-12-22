using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// The AI fallback of the product yield groups (docs/nutrition-final-weight-plan.md section 2.6): for a product the deterministic rules
/// cannot group, the model picks one <see cref="YieldGroup"/> or says it does not know. It runs only offline (the importer's
/// <c>classify-yield-groups --ai</c> verb), never at request time. An Admin can change the result.
/// <para>
/// The model labels, it never supplies numbers. The answer has a fixed label and a confidence and nothing else.
/// </para>
/// <para>
/// Two paths, one prompt and one validator, like <see cref="IProductNutritionMatcher"/>. <see cref="ClassifyAsync"/> is synchronous (route
/// <c>classify-yield-groups</c>: Gemma, then <c>openai/gpt-6-luna-pro</c> once). The batch methods use the <c>bulk-shop-hints</c> route,
/// resumable from the batch id alone: poll with <b>the same request</b>, delete after the results are stored.
/// </para>
/// Product keys are opaque strings (1-64 characters of A-Z a-z 0-9 _ . : -). Batch-level mistakes throw
/// <c>FluentValidation.ValidationException</c>; provider failures throw <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IYieldGroupClassifier
{
    /// <summary>Classifies now, in chunks of <see cref="YieldGroupLimits.ChunkSize"/> products per model call.</summary>
    Task<AiBatchResult<YieldGroupLabel>> ClassifyAsync(
        IReadOnlyList<YieldGroupInput> products,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitAsync(YieldGroupBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<YieldGroupLabel>> PollAsync(
        string batchId,
        YieldGroupBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>
/// One product to group, as data for the model: its Bulgarian name and, when known, its English name, its category (a
/// <c>ProductCategory</c> code or a plain label), and the matched reference food's name and source food group. Over-long text is cut.
/// </summary>
public sealed record YieldGroupInput(
    string Key,
    string BgName,
    string? EnName,
    string? Category,
    string? FoodName,
    string? FoodGroup);

/// <summary>The products of one batch submission (1 to <see cref="YieldGroupLimits.MaxProductsPerBatch"/>).</summary>
public sealed record YieldGroupBatchRequest(IReadOnlyList<YieldGroupInput> Products);

/// <summary>
/// A validated answer. <c>YieldGroup</c> is null when the model does not know (store no group);
/// <see cref="Domain.Nutrition.YieldGroup.NoChange"/> is a real label, not "unknown". <c>Confidence</c> is
/// <see cref="YieldGroupVocabulary.High"/> or <see cref="YieldGroupVocabulary.Low"/>; it is always low when <c>YieldGroup</c> is null.
/// </summary>
public sealed record YieldGroupLabel(string Key, YieldGroup? YieldGroup, string Confidence);

public static class YieldGroupVocabulary
{
    public const string High = "high";
    public const string Low = "low";

    /// <summary>The wire value that means "cannot tell". It maps to no group.</summary>
    public const string Unknown = "unknown";

    public static IReadOnlyList<string> Confidences { get; } = [High, Low];

    /// <summary>The wire values: every <see cref="YieldGroup"/> member name, then <see cref="Unknown"/>.</summary>
    public static IReadOnlyList<string> Labels { get; } = [.. Enum.GetNames<YieldGroup>(), Unknown];
}

public static class YieldGroupLimits
{
    public const int MaxProductsPerBatch = 5_000;

    /// <summary>Products per model call and per provider batch request.</summary>
    public const int ChunkSize = 50;

    public const int MaxNameLength = 200;

    public const int MaxLabelLength = 80;

    public const int MaxOutputTokens = 8_192;
}
