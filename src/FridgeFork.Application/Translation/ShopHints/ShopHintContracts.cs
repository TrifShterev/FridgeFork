using FridgeFork.Application.Translation.Ai;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Translation.ShopHints;

/// <summary>
/// Offline drafting of web-shop search terms and typical pack sizes for catalogue products (Smart Shopping Basket,
/// docs/smart-shopping-basket-plan.md T4). Runs only in batch jobs (the importer's <c>draft-shop-hints</c> verb): it is never
/// called at request time, and nothing under <c>/me/shopping-basket</c> may depend on it. Every result is a Draft until an
/// Admin reviews it; users see Reviewed hints only.
/// <para>
/// Same shape as <see cref="IBatchTranslationService"/>: <see cref="SubmitAsync"/> sends the batch and returns a ticket whose
/// <c>BatchId</c> the caller persists; any later run calls <see cref="PollAsync"/> with that id and <b>the same request</b>
/// (same products, same order, same targets) until the state is final. While Pending, <c>Result</c> is null; once Completed
/// it holds the validated hints and the failures to retry. After Failed, Expired or Cancelled, <c>Result</c> stays null and the
/// caller resubmits. Call <see cref="DeleteBatchAsync"/> after the results are stored.
/// </para>
/// Product keys are opaque strings (the caller uses the product id's text, 1-64 characters of A-Z a-z 0-9 _ . : -). An answer
/// whose key was not sent is ignored, so the AI can never invent or change a product id. Batch-level mistakes throw
/// <c>FluentValidation.ValidationException</c>; provider failures throw <see cref="AiClientException"/>.
/// </summary>
public interface IShopHintDrafter
{
    Task<BatchTranslationTicket> SubmitAsync(ShopHintBatchRequest request, CancellationToken cancellationToken = default);

    Task<BatchTranslationPoll<ShopHint>> PollAsync(
        string batchId,
        ShopHintBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a finished batch at the provider (its stored requests and results).</summary>
    Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default);
}

/// <summary>A product name and its synonyms in one language.</summary>
public sealed record ShopHintNames(string Name, IReadOnlyList<string> Synonyms);

/// <summary>
/// One catalogue product as data for the model. <c>Category</c> is a <see cref="ClassificationVocabulary.ProductCategory"/>
/// code. A language the product has no names in is null (at least one language must have a name).
/// </summary>
public sealed record ShopHintProductInput(
    string Key,
    string Category,
    bool IsPantryStaple,
    ShopHintNames? Bg,
    ShopHintNames? En,
    ShopHintNames? Fi);

/// <summary><c>Targets</c> holds 1 to 3 distinct languages; one hint per product and target comes back.</summary>
public sealed record ShopHintBatchRequest(IReadOnlyList<ShopHintProductInput> Products, IReadOnlyList<TranslationLanguage> Targets);

/// <summary>A typical shop pack: one amount in an allowed <see cref="ShopHintVocabulary.PackUnits"/> unit.</summary>
public sealed record ShopHintPack(decimal Amount, Unit Unit);

/// <summary>
/// A validated draft. <c>ShopSearchTerm</c> is plain text of 1-80 characters. <c>TypicalPack</c> is null when the model was
/// unsure or its pack was out of bounds. <c>Confidence</c> is 0-1. The importer stores it as Draft; an Admin reviews it.
/// </summary>
public sealed record ShopHint(string Key, TranslationLanguage Language, string ShopSearchTerm, ShopHintPack? TypicalPack, double Confidence);

public static class ShopHintLimits
{
    public const int MaxProductsPerBatch = 2_000;

    /// <summary>Products per provider request (per target language).</summary>
    public const int ProductChunkSize = 50;

    public const int MaxTermLength = 80;

    public const int MaxNameLength = 120;

    public const int MaxSynonyms = 6;

    public const int MaxOutputTokens = 8_192;
}

/// <summary>The fixed vocabulary of the drafting task, and the pack bounds the validator enforces.</summary>
public static class ShopHintVocabulary
{
    /// <summary>The wire value of "no pack" in the schema's unit field (the schema subset has no nullable type).</summary>
    public const string NoPack = "None";

    /// <summary>The only units a typical pack may use, exactly the names of the Domain <c>Unit</c> members.</summary>
    public static IReadOnlyList<string> PackUnits { get; } =
    [
        nameof(Unit.Gram),
        nameof(Unit.Kilogram),
        nameof(Unit.Millilitre),
        nameof(Unit.Litre),
        nameof(Unit.Piece),
        nameof(Unit.Packet),
        nameof(Unit.Can),
        nameof(Unit.Jar),
        nameof(Unit.Bottle),
        nameof(Unit.Bunch),
        nameof(Unit.Head),
    ];

    /// <summary>The wire values of the unit field: <see cref="PackUnits"/> plus <see cref="NoPack"/>.</summary>
    public static IReadOnlyList<string> WireUnits { get; } = [.. PackUnits, NoPack];

    /// <summary>The inclusive amount range of a pack in a unit, or false when the unit is not allowed.</summary>
    public static bool TryGetBounds(Unit unit, out decimal min, out decimal max)
    {
        switch (unit)
        {
            case Unit.Gram:
            case Unit.Millilitre:
                (min, max) = (1m, 25_000m);
                return true;
            case Unit.Kilogram:
            case Unit.Litre:
                (min, max) = (0.01m, 25m);
                return true;
            case Unit.Piece:
                (min, max) = (1m, 500m);
                return true;
            case Unit.Packet:
            case Unit.Can:
            case Unit.Jar:
            case Unit.Bottle:
            case Unit.Bunch:
            case Unit.Head:
                (min, max) = (1m, 100m);
                return true;
            default:
                (min, max) = (0m, 0m);
                return false;
        }
    }

    public static bool TryParsePackUnit(string? code, out Unit unit)
    {
        if (code is not null && PackUnits.Contains(code, StringComparer.Ordinal) && Enum.TryParse(code, ignoreCase: false, out unit))
        {
            return true;
        }

        unit = Unit.Unspecified;
        return false;
    }
}
