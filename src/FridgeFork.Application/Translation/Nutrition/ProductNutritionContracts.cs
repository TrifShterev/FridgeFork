namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// The AI chooser of the nutrition round (docs/nutrition-plan.md section 8): for a catalogue product whose best deterministic match is
/// weak, the model picks the ONE food from a short list that the importer offers, or says none fits. It runs only offline (the importer's
/// <c>match-nutrition --ai</c> verb), never at request time, and every result is a suggestion: the importer stores it as Suggested and an
/// Admin confirms it.
/// <para>
/// The model chooses, it never supplies. It cannot name a food that was not offered (the validator fails the item), and the answer has no
/// numeric field (the strict parser fails any extra member), so no nutrient value, density or weight can come from it.
/// </para>
/// <para>
/// Two paths, one prompt and one validator, like <c>IProductAllergenDrafter</c>. <see cref="MatchAsync"/> is synchronous (route
/// <c>match-product-nutrition</c>: Gemma, then <c>openai/gpt-6-luna-pro</c> once). <see cref="SubmitAsync"/> / <see cref="PollAsync"/> /
/// <see cref="DeleteBatchAsync"/> use the provider batch API on the <c>bulk-shop-hints</c> route, resumable from the batch id alone: poll
/// with <b>the same request</b>, delete after the results are stored.
/// </para>
/// Product keys and candidate keys are opaque strings (1-64 characters of A-Z a-z 0-9 _ . : -). Batch-level mistakes throw
/// <c>FluentValidation.ValidationException</c>; provider failures throw <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IProductNutritionMatcher
{
    /// <summary>Matches now, in chunks of <see cref="ProductNutritionLimits.ChunkSize"/> products per model call.</summary>
    Task<AiBatchResult<ProductNutritionPick>> MatchAsync(
        IReadOnlyList<ProductNutritionInput> products,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitAsync(ProductNutritionBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<ProductNutritionPick>> PollAsync(
        string batchId,
        ProductNutritionBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>
/// One product to match, as data for the model: its Bulgarian name and, when known, English and Finnish names, a few synonyms and its
/// category (a <c>ProductCategory</c> code or a plain label), plus 1 to <see cref="ProductNutritionLimits.MaxCandidates"/> candidates.
/// </summary>
public sealed record ProductNutritionInput(
    string Key,
    string BgName,
    string? EnName,
    string? FiName,
    IReadOnlyList<string> Synonyms,
    string? Category,
    IReadOnlyList<NutritionCandidate> Candidates);

/// <summary>
/// One food the model may pick. <c>Key</c> is opaque and only meaningful for this product (the importer maps it back to the food).
/// <c>Source</c> is a short source label (for example "fineli", "usda-sr", "ncpha"), <c>State</c> a short label ("raw", "cooked", "dried",
/// "processed", "unknown"), <c>IsDish</c> marks a prepared dish (never an ingredient on its own), and <c>Summary</c> a short plain-text
/// nutrient line the importer builds from stored values (for example "52 kcal; P 0.3; F 0.2; C 13.8 per 100 g"), so the model can sanity-check
/// the match. The model never returns or changes any of it.
/// </summary>
public sealed record NutritionCandidate(string Key, string Name, string Source, string State, bool IsDish, string Summary);

/// <summary>The products of one batch submission (1 to <see cref="ProductNutritionLimits.MaxProductsPerBatch"/>).</summary>
public sealed record ProductNutritionBatchRequest(IReadOnlyList<ProductNutritionInput> Products);

/// <summary>
/// A validated pick. <c>CandidateKey</c> is one of the keys offered for that product, or null when the model said none fits.
/// <c>State</c> is <see cref="ProductNutritionVocabulary.Raw"/> or <see cref="ProductNutritionVocabulary.Cooked"/>: the state the product is
/// normally used in. <c>Confidence</c> is <see cref="ProductNutritionVocabulary.High"/> or <see cref="ProductNutritionVocabulary.Low"/>.
/// <c>Reason</c> is plain text of at most <see cref="ProductNutritionLimits.MaxReasonLength"/> characters, for the reviewer only.
/// </summary>
public sealed record ProductNutritionPick(string Key, string? CandidateKey, string State, string Confidence, string Reason);

public static class ProductNutritionVocabulary
{
    public const string High = "high";
    public const string Low = "low";
    public const string Raw = "raw";
    public const string Cooked = "cooked";

    /// <summary>The wire value that means "no candidate fits". It is never a valid candidate key.</summary>
    public const string None = "none";

    public static IReadOnlyList<string> Confidences { get; } = [High, Low];

    public static IReadOnlyList<string> States { get; } = [Raw, Cooked];
}

public static class ProductNutritionLimits
{
    public const int MaxProductsPerBatch = 5_000;

    /// <summary>Products per model call and per provider batch request (the plan says 20-50).</summary>
    public const int ChunkSize = 50;

    /// <summary>Candidates offered per product (the plan: up to 8).</summary>
    public const int MaxCandidates = 8;

    public const int MaxSynonyms = 10;

    public const int MaxNameLength = 120;

    public const int MaxCategoryLength = 40;

    public const int MaxLabelLength = 24;

    public const int MaxSummaryLength = 160;

    public const int MaxReasonLength = 200;

    public const int MaxOutputTokens = 16_384;
}
