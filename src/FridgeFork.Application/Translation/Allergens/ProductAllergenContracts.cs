namespace FridgeFork.Application.Translation.Allergens;

/// <summary>
/// Offline drafting of the EU Annex II allergens of generic catalogue products (allergen labelling, docs/allergen-labelling-plan.md
/// section 5.2). It runs only in batch jobs (the importer's <c>draft-allergens</c> verb), never at request time. Every result is a
/// draft: the importer stores it as Suggested, an Admin confirms it, and users see Confirmed values only.
/// <para>
/// Two paths, one prompt and one validator. <see cref="DraftAsync"/> is synchronous (the <c>draft-product-allergens</c> route:
/// classification model, then the fallback model). <see cref="SubmitAsync"/> / <see cref="PollAsync"/> / <see cref="DeleteBatchAsync"/>
/// use the provider batch API on the <c>bulk-shop-hints</c> route, with the same resumable flow as <c>IShopHintDrafter</c>: persist
/// the batch id, poll later with <b>the same request</b>, delete after the results are stored.
/// </para>
/// Product keys are opaque strings (1-64 characters of A-Z a-z 0-9 _ . : -). An answer for a key that was not sent is ignored, so the
/// AI can never invent or change a product id. Batch-level mistakes throw <c>FluentValidation.ValidationException</c>; provider
/// failures throw <see cref="Ai.AiClientException"/>.
/// </summary>
public interface IProductAllergenDrafter
{
    /// <summary>Drafts allergens now, in chunks of <see cref="ProductAllergenLimits.ChunkSize"/> products per model call.</summary>
    Task<AiBatchResult<ProductAllergenDraft>> DraftAsync(
        IReadOnlyList<ProductAllergenInput> products,
        CancellationToken cancellationToken = default);

    Task<BatchTranslationTicket> SubmitAsync(ProductAllergenBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<ProductAllergenDraft>> PollAsync(
        string batchId,
        ProductAllergenBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>A product as data for the model: its name in the source language (Bulgarian from the catalogue) and, when known, in English.</summary>
public sealed record ProductAllergenInput(string Key, string Name, string? EnglishName = null);

/// <summary>The products of one batch submission (1 to <see cref="ProductAllergenLimits.MaxProductsPerBatch"/>).</summary>
public sealed record ProductAllergenBatchRequest(IReadOnlyList<ProductAllergenInput> Products);

/// <summary>
/// A validated draft. <c>Allergens</c> holds <see cref="ClassificationVocabulary.AllergenCode"/> codes in vocabulary order, already
/// normalized (a cereal or nut code comes with its category) and valid (Gluten has a cereal, Nuts has a nut); empty means none.
/// <c>Confidence</c> is <see cref="ProductAllergenVocabulary.High"/> or <see cref="ProductAllergenVocabulary.Low"/>.
/// <c>Reason</c> is plain text of at most <see cref="ProductAllergenLimits.MaxReasonLength"/> characters, for the reviewer only.
/// </summary>
public sealed record ProductAllergenDraft(string Key, IReadOnlyList<string> Allergens, string Confidence, string Reason);

public static class ProductAllergenVocabulary
{
    public const string High = "high";
    public const string Low = "low";

    public static IReadOnlyList<string> Confidences { get; } = [High, Low];
}

public static class ProductAllergenLimits
{
    public const int MaxProductsPerBatch = 2_000;

    /// <summary>Products per model call and per provider batch request (the plan says 20-50).</summary>
    public const int ChunkSize = 50;

    public const int MaxNameLength = 120;

    public const int MaxReasonLength = 200;

    public const int MaxOutputTokens = 16_384;
}
