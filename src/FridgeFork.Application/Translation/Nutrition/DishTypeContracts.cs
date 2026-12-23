using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// The AI fallback of the final-weight dish types (docs/nutrition-final-weight-plan.md section 2.4): for a recipe the deterministic rules
/// cannot settle, the model picks one <see cref="DishType"/> or says it does not know. It runs only offline (the importer's
/// <c>classify-dish-types --ai</c> verb), never at request time.
/// <para>
/// The model labels, it never supplies numbers. The answer has a fixed label and a confidence and nothing else (the strict parser fails any
/// extra member), so no yield factor, weight or gram can come from it.
/// </para>
/// <para>
/// Two paths, one prompt and one validator, like <see cref="IProductNutritionMatcher"/>. <see cref="ClassifyAsync"/> is synchronous (route
/// <c>classify-dish-types</c>: Gemma, then <c>openai/gpt-6-luna-pro</c> once). <see cref="SubmitAsync"/> / <see cref="PollAsync"/> /
/// <see cref="DeleteBatchAsync"/> use the provider batch API on the <c>bulk-shop-hints</c> route, resumable from the batch id alone: poll
/// with <b>the same request</b>, delete after the results are stored.
/// </para>
/// Recipe keys are opaque strings (1-64 characters of A-Z a-z 0-9 _ . : -). Batch-level mistakes throw
/// <c>FluentValidation.ValidationException</c>; provider failures throw <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IDishTypeClassifier
{
    /// <summary>Classifies now, in chunks of <see cref="DishTypeLimits.ChunkSize"/> recipes per model call.</summary>
    Task<AiBatchResult<DishTypeLabel>> ClassifyAsync(
        IReadOnlyList<DishTypeInput> recipes,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitAsync(DishTypeBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<DishTypeLabel>> PollAsync(
        string batchId,
        DishTypeBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>
/// One recipe to classify, as data for the model. <c>Course</c> and <c>SourceCategory</c> are optional plain labels. Pass the raw lists:
/// over-long text is cut, not rejected. Sent are the title, up to <see cref="DishTypeLimits.MaxIngredients"/> ingredient names, and up to
/// <see cref="DishTypeLimits.MaxStepsSent"/> steps (the first and the last ones, because the cooking method is often at the end) of at most
/// <see cref="DishTypeLimits.MaxStepCharactersSent"/> characters (the start and the end of a longer step). A recipe may have no steps and no
/// ingredients; it needs a title.
/// </summary>
public sealed record DishTypeInput(
    string Key,
    string Title,
    string? Course,
    string? SourceCategory,
    IReadOnlyList<string> IngredientNames,
    IReadOnlyList<string> Steps);

/// <summary>The recipes of one batch submission (1 to <see cref="DishTypeLimits.MaxRecipesPerBatch"/>).</summary>
public sealed record DishTypeBatchRequest(IReadOnlyList<DishTypeInput> Recipes);

/// <summary>
/// A validated answer. <c>DishType</c> is null when the model does not know (store no label). <c>Confidence</c> is
/// <see cref="DishTypeVocabulary.High"/> or <see cref="DishTypeVocabulary.Low"/>; it is always low when <c>DishType</c> is null.
/// </summary>
public sealed record DishTypeLabel(string Key, DishType? DishType, string Confidence);

public static class DishTypeVocabulary
{
    public const string High = "high";
    public const string Low = "low";

    /// <summary>The wire value that means "cannot tell". It maps to no label.</summary>
    public const string Unknown = "unknown";

    public static IReadOnlyList<string> Confidences { get; } = [High, Low];

    /// <summary>The wire values: every <see cref="DishType"/> member name, then <see cref="Unknown"/>.</summary>
    public static IReadOnlyList<string> Labels { get; } = [.. Enum.GetNames<DishType>(), Unknown];
}

public static class DishTypeLimits
{
    public const int MaxRecipesPerBatch = 5_000;

    /// <summary>Recipes per model call and per provider batch request.</summary>
    public const int ChunkSize = 25;

    public const int MaxTitleLength = TranslationLimits.MaxTitleLength;

    public const int MaxLabelLength = ClassificationLimits.MaxSourceCategoryLength;

    public const int MaxIngredients = TranslationLimits.MaxIngredients;

    public const int MaxIngredientNameLength = TranslationLimits.MaxIngredientNameLength;

    public const int MaxStepsSent = 10;

    public const int MaxStepCharactersSent = 400;

    public const int MaxOutputTokens = 8_192;
}
