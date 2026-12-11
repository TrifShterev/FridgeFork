using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using AllergenCode = FridgeFork.Application.Translation.ClassificationVocabulary.AllergenCode;

namespace FridgeFork.Application.Admin.Allergens;

// ---------------------------------------------------------------- Contracts

/// <summary>The input of <c>GET /api/v1/admin/allergens</c> (the allergen review queue).</summary>
/// <param name="Status">The status to list (default <c>all</c>).</param>
/// <param name="Confidence">The AI draft confidence to list (default <c>any</c>).</param>
/// <param name="Q">A name search in any language (or the external id), 1–100 characters of plain text, or null.</param>
/// <param name="Sort"><c>usage</c> (default) or <c>lowFirst</c>.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record AllergenReviewQueueQuery(
    AllergenReviewStatusFilter? Status,
    AllergenConfidenceFilter? Confidence,
    string? Q,
    AllergenReviewSort? Sort,
    int? Page,
    int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;
}

/// <summary>Rules for <see cref="AllergenReviewQueueQuery"/>.</summary>
public sealed class AllergenReviewQueueQueryValidator : AbstractValidator<AllergenReviewQueueQuery>
{
    public AllergenReviewQueueQueryValidator()
    {
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Confidence).IsInEnum().When(q => q.Confidence is not null);
        RuleFor(q => q.Sort).IsInEnum().When(q => q.Sort is not null);
        RuleFor(q => q.Q).Cascade(CascadeMode.Stop)
            .Must(q => q!.Trim().Length <= AllergenReviewQueueQuery.MaxSearchLength)
            .WithMessage($"'q' must be at most {AllergenReviewQueueQuery.MaxSearchLength} characters.")
            .PlainTextLine()
            .When(q => !string.IsNullOrWhiteSpace(q.Q));
        RuleFor(q => q.Page).InclusiveBetween(1, 100_000).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, AllergenReviewQueueQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>A product's allergen review status.</summary>
public enum AllergenReviewState
{
    /// <summary>No AI draft and no review yet.</summary>
    Unclassified = 0,

    /// <summary>An AI draft, not shown to users.</summary>
    Suggested = 1,

    /// <summary>Confirmed by a reviewer: the only state users ever see.</summary>
    Confirmed = 2,
}

/// <summary>How sure the AI was about its draft (shown to the reviewer only).</summary>
public enum AllergenDraftConfidenceLevel
{
    /// <summary>The AI was sure.</summary>
    High = 0,

    /// <summary>The AI was unsure: review with care.</summary>
    Low = 1,
}

/// <summary>A product in the allergen review queue. Includes the AI draft, which users never see.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ExternalId">The import key (the normalized Bulgarian name), or null for products that were not imported.</param>
/// <param name="Names">The product's names in every language (any translation status).</param>
/// <param name="UsageCount">Recipe ingredient lines that use the product (the queue's default order).</param>
/// <param name="Allergens">
/// The stored allergen codes (camelCase, see <c>GET /admin/allergens/codes</c>): the AI draft when <c>suggested</c>, the
/// reviewed set when <c>confirmed</c> (empty = none of the 14), empty when <c>unclassified</c>. Detail codes (a cereal, a
/// nut) always come with their category (<c>gluten</c>, <c>nuts</c>).
/// </param>
/// <param name="Status"><c>unclassified</c>, <c>suggested</c> or <c>confirmed</c>.</param>
/// <param name="DraftConfidence">The AI draft's confidence, or null when there is no draft note. Kept after confirmation.</param>
/// <param name="DraftReason">The AI draft's short reason (plain text), or null. Kept after confirmation.</param>
/// <param name="ReviewedAt">When a reviewer last confirmed the set (UTC), or null.</param>
public sealed record AllergenReviewRowDto(
    Guid ProductId,
    string? ExternalId,
    ProductNamesDto Names,
    int UsageCount,
    IReadOnlyList<string> Allergens,
    AllergenReviewState Status,
    AllergenDraftConfidenceLevel? DraftConfidence,
    string? DraftReason,
    DateTimeOffset? ReviewedAt)
{
    internal static AllergenReviewRowDto From(AllergenReviewRecord record)
    {
        var status = record.Status switch
        {
            ClassificationStatus.Confirmed => AllergenReviewState.Confirmed,
            ClassificationStatus.Suggested or ClassificationStatus.Source => AllergenReviewState.Suggested,
            _ => AllergenReviewState.Unclassified,
        };
        AllergenDraftConfidenceLevel? confidence = record.DraftConfidence?.Trim().ToLowerInvariant() switch
        {
            "high" => AllergenDraftConfidenceLevel.High,
            "low" => AllergenDraftConfidenceLevel.Low,
            _ => null,
        };
        return new AllergenReviewRowDto(
            record.ProductId,
            record.ExternalId,
            new ProductNamesDto(NameOrNull(record.NameBg), NameOrNull(record.NameEn), NameOrNull(record.NameFi)),
            record.UsageCount,
            status == AllergenReviewState.Unclassified ? [] : AllergenCode.ToCodes(record.Allergens),
            status,
            confidence,
            string.IsNullOrWhiteSpace(record.DraftReason) ? null : record.DraftReason,
            Utc.From(record.ReviewedAt));
    }

    private static string? NameOrNull(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;
}

/// <summary>A page of the allergen review queue.</summary>
/// <param name="Items">The page.</param>
/// <param name="Status">The applied status filter.</param>
/// <param name="Confidence">The applied confidence filter.</param>
/// <param name="Q">The applied search (trimmed), or null.</param>
/// <param name="Sort">The applied order.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Products matching the filters.</param>
public sealed record AllergenReviewPageResponse(
    IReadOnlyList<AllergenReviewRowDto> Items,
    AllergenReviewStatusFilter Status,
    AllergenConfidenceFilter Confidence,
    string? Q,
    AllergenReviewSort Sort,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>
/// The allergen codes the review editor offers, grouped (camelCase, in display order). The UI translates them with the
/// official Annex II wording. A cereal code implies <c>gluten</c>, a nut code implies <c>nuts</c>.
/// </summary>
/// <param name="Categories">The 14 EU Annex II categories.</param>
/// <param name="Cereals">The gluten cereals (<c>gluten</c> needs at least one).</param>
/// <param name="Nuts">The tree nuts (<c>nuts</c> needs at least one).</param>
public sealed record AllergenCodesResponse(
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Cereals,
    IReadOnlyList<string> Nuts)
{
    internal static AllergenCodesResponse Instance { get; } = new(
        AllergenCode.ToCodes(AllergenMasks.Categories),
        AllergenCode.ToCodes(AllergenMasks.Cereals),
        AllergenCode.ToCodes(AllergenMasks.Nuts));
}

/// <summary>
/// An admin's confirmation of one product's allergens (<c>PUT /api/v1/admin/products/{id}/allergens</c>).
/// </summary>
/// <param name="Allergens">
/// Every allergen the generic product contains, as codes (<c>GET /admin/allergens/codes</c>). Required; an empty list
/// confirms "none of the 14". A cereal or nut code adds its category; <c>gluten</c> needs a cereal and <c>nuts</c> a nut.
/// </param>
public sealed record ConfirmProductAllergensRequest(
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<string>? Allergens) : IAllergenCodeList
{
    /// <summary>The most codes one request may carry (every code once, with room for repeats).</summary>
    public const int MaxCodes = AllergenCodeList.MaxCodes;

    /// <summary>The OR of the codes, normalized (cereal ⇒ gluten, nut ⇒ nuts). Unknown codes are ignored (the validator rejects them).</summary>
    internal Allergen ToFlags() => AllergenCodeList.ToFlags(Allergens);
}

/// <summary>Anything that carries a list of allergen codes to confirm (one product's set).</summary>
public interface IAllergenCodeList
{
    /// <summary>The allergen codes (see <c>GET /admin/allergens/codes</c>); null when missing.</summary>
    IReadOnlyList<string>? Allergens { get; }
}

/// <summary>Helpers for an allergen code list.</summary>
public static class AllergenCodeList
{
    /// <summary>The most codes one product's list may carry (every code once, with room for repeats).</summary>
    public const int MaxCodes = 64;

    /// <summary>The OR of the codes, normalized (cereal ⇒ gluten, nut ⇒ nuts). Unknown codes are ignored (the validator rejects them).</summary>
    internal static Allergen ToFlags(IReadOnlyList<string>? codes)
    {
        var flags = Allergen.None;
        foreach (var code in codes ?? [])
        {
            if (AllergenCode.TryParse(code, out var flag))
            {
                flags |= flag;
            }
        }

        return AllergenRules.Normalize(flags);
    }
}

/// <summary>
/// The allergen code rules shared by the single and the bulk confirmation: an allow-list of codes and the Annex II detail
/// rules. Every error key is <c>allergens</c> (under a collection: <c>items[3].allergens</c>).
/// </summary>
/// <typeparam name="T">The model that carries the codes.</typeparam>
public abstract class AllergenCodeListValidator<T> : AbstractValidator<T>
    where T : IAllergenCodeList
{
    protected AllergenCodeListValidator()
    {
        RuleFor(r => r.Allergens).NotNull()
            .WithMessage("'allergens' is required (an empty list means none of the 14).");
        RuleFor(r => r.Allergens!.Count).LessThanOrEqualTo(AllergenCodeList.MaxCodes)
            .OverridePropertyName("allergens")
            .When(r => r.Allergens is not null);
        // One rule on the list (not RuleForEach), so the error key is exactly "allergens", never "allergens[0]".
        RuleFor(r => r.Allergens)
            .Must(codes => codes!.All(code => AllergenCode.TryParse(code, out _)))
            .WithMessage(r => $"Not allergen codes: {string.Join(", ", r.Allergens!.Where(code => !AllergenCode.TryParse(code, out _)).Distinct(StringComparer.Ordinal).Select(code => $"'{code}'"))}.")
            .OverridePropertyName("allergens")
            .When(r => r.Allergens is not null && r.Allergens.Count <= AllergenCodeList.MaxCodes);
        RuleFor(r => r)
            .Must(r => (AllergenCodeList.ToFlags(r.Allergens) & Allergen.Gluten) == Allergen.None || (AllergenCodeList.ToFlags(r.Allergens) & AllergenMasks.Cereals) != Allergen.None)
            .WithMessage($"'gluten' needs at least one cereal: {string.Join(", ", AllergenCode.ToCodes(AllergenMasks.Cereals))}.")
            .OverridePropertyName("allergens")
            .When(AllCodesKnown);
        RuleFor(r => r)
            .Must(r => (AllergenCodeList.ToFlags(r.Allergens) & Allergen.Nuts) == Allergen.None || (AllergenCodeList.ToFlags(r.Allergens) & AllergenMasks.Nuts) != Allergen.None)
            .WithMessage($"'nuts' needs at least one nut: {string.Join(", ", AllergenCode.ToCodes(AllergenMasks.Nuts))}.")
            .OverridePropertyName("allergens")
            .When(AllCodesKnown);
        // Known codes can set no undefined bit, so the two rules above are exactly AllergenRules.IsValid.
    }

    private static bool AllCodesKnown(T r) =>
        r.Allergens is not null
        && r.Allergens.Count <= AllergenCodeList.MaxCodes
        && r.Allergens.All(code => AllergenCode.TryParse(code, out _));
}

/// <summary>Rules for <see cref="ConfirmProductAllergensRequest"/>: an allow-list of codes and the Annex II detail rules.</summary>
public sealed class ConfirmProductAllergensRequestValidator : AllergenCodeListValidator<ConfirmProductAllergensRequest>;

/// <summary>One product of a bulk allergen confirmation.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Allergens">
/// Every allergen the generic product contains, as codes. Required; an empty list confirms "none of the 14". Same rules
/// as the single confirmation.
/// </param>
public sealed record ConfirmProductAllergensBulkItem(
    Guid ProductId,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<string>? Allergens) : IAllergenCodeList;

/// <summary>
/// An admin's confirmation of a page of products' allergens (<c>POST /api/v1/admin/allergens/confirm</c>).
/// </summary>
/// <param name="Items">1..100 products, each at most once.</param>
public sealed record ConfirmProductAllergensBulkRequest(
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<ConfirmProductAllergensBulkItem>? Items)
{
    /// <summary>The most products one bulk confirmation may carry (the review queue's largest page).</summary>
    public const int MaxItems = AllergenReviewQueueQuery.MaxPageSize;
}

/// <summary>Rules for <see cref="ConfirmProductAllergensBulkItem"/>: a product id and the single confirmation's code rules.</summary>
public sealed class ConfirmProductAllergensBulkItemValidator : AllergenCodeListValidator<ConfirmProductAllergensBulkItem>
{
    public ConfirmProductAllergensBulkItemValidator()
    {
        RuleFor(i => i.ProductId).NotEmpty();
    }
}

/// <summary>
/// Rules for <see cref="ConfirmProductAllergensBulkRequest"/>: 1..100 items, no product twice, and every item valid
/// (the whole request is rejected otherwise; keys like <c>items[3].allergens</c>).
/// </summary>
public sealed class ConfirmProductAllergensBulkRequestValidator : AbstractValidator<ConfirmProductAllergensBulkRequest>
{
    public ConfirmProductAllergensBulkRequestValidator()
    {
        RuleFor(r => r.Items).NotNull().WithMessage("'items' is required.");
        RuleFor(r => r.Items!.Count).InclusiveBetween(1, ConfirmProductAllergensBulkRequest.MaxItems)
            .OverridePropertyName("items")
            .When(r => r.Items is not null);
        RuleFor(r => r.Items)
            .Must(items => DuplicateIds(items!).Count == 0)
            .WithMessage(r => $"Products listed more than once: {string.Join(", ", DuplicateIds(r.Items!))}.")
            .OverridePropertyName("items")
            .When(WithinSize);
        RuleForEach(r => r.Items)
            .NotNull()
            .SetValidator(new ConfirmProductAllergensBulkItemValidator())
            .When(WithinSize);
    }

    private static bool WithinSize(ConfirmProductAllergensBulkRequest r) =>
        r.Items is not null && r.Items.Count is >= 1 and <= ConfirmProductAllergensBulkRequest.MaxItems;

    internal static List<Guid> DuplicateIds(IReadOnlyList<ConfirmProductAllergensBulkItem?> items) =>
        [.. items
            .Where(i => i is not null && i.ProductId != Guid.Empty)
            .GroupBy(i => i!.ProductId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)];
}

/// <summary>The outcome of a bulk allergen confirmation.</summary>
/// <param name="Items">The confirmed products' review rows afterwards, in request order.</param>
/// <param name="NotFound">The requested product ids that do not exist (skipped, not an error), in request order.</param>
/// <param name="NotDrafted">
/// The requested product ids that had no AI draft (<c>unclassified</c>) when written (skipped, nothing stored, not an
/// error), in request order. A bulk confirmation never confirms an undrafted product; review those one at a time with
/// <c>PUT /admin/products/{id}/allergens</c>.
/// </param>
public sealed record ConfirmProductAllergensBulkResponse(
    IReadOnlyList<AllergenReviewRowDto> Items,
    IReadOnlyList<Guid> NotFound,
    IReadOnlyList<Guid> NotDrafted);

/// <summary>A confirmation: the route's product and the body.</summary>
/// <param name="ProductId">The product (route).</param>
/// <param name="Body">The confirmation.</param>
public sealed record ConfirmProductAllergensCommand(Guid ProductId, ConfirmProductAllergensRequest Body);

/// <summary>Rules for <see cref="ConfirmProductAllergensCommand"/> (the body is validated on its own).</summary>
public sealed class ConfirmProductAllergensCommandValidator : AbstractValidator<ConfirmProductAllergensCommand>
{
    public ConfirmProductAllergensCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the allergen review queue (Admin and above): products by recipe usage (or low-confidence drafts first),
/// filtered by status, draft confidence and a name search, with the AI draft, its confidence and reason for the reviewer.
/// Read-only, not audited.
/// </summary>
public sealed class GetAllergenReviewPageHandler(IProductAllergenStore store, ICurrentUser caller)
{
    public async Task<AllergenReviewPageResponse> HandleAsync(AllergenReviewQueueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var status = query.Status ?? AllergenReviewStatusFilter.All;
        var confidence = query.Confidence ?? AllergenConfidenceFilter.Any;
        var sort = query.Sort ?? AllergenReviewSort.Usage;
        var search = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? AllergenReviewQueueQuery.DefaultPageSize;
        var result = await store.ListAsync(
            new AllergenReviewQuery(status, confidence, search, sort, page, pageSize),
            cancellationToken);
        return new AllergenReviewPageResponse(
            [.. result.Items.Select(AllergenReviewRowDto.From)],
            status,
            confidence,
            search,
            sort,
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>Use case: the grouped allergen code list of the review editor (Admin and above). Static; not audited.</summary>
public sealed class GetAllergenCodesHandler(ICurrentUser caller)
{
    public AllergenCodesResponse Handle()
    {
        caller.RequireAdmin();
        return AllergenCodesResponse.Instance;
    }
}

/// <summary>
/// Use case: confirm one product's allergens (Admin and above). The codes are normalized (a cereal adds <c>gluten</c>,
/// a nut adds <c>nuts</c>) and stored as <c>Confirmed</c> with the reviewer and time; an empty list confirms "none of the
/// 14". The AI draft note is kept. A product without an AI draft (<c>unclassified</c>) may be confirmed here: one row
/// reviewed and saved on purpose is a deliberate review. The in-memory catalogue is patched right away (no database
/// read), so later allergen views see the confirmed set. 404 unknown product. Audited (<c>products.allergens-reviewed</c>:
/// old → new codes, the status before), in the same commit as the confirmation.
/// </summary>
public sealed class ConfirmProductAllergensHandler(
    IProductAllergenStore store,
    CatalogueIndex index,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AllergenReviewRowDto> HandleAsync(ConfirmProductAllergensCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var allergens = command.Body.ToFlags();
        if (!AllergenRules.IsValid(allergens))
        {
            // The validator ran at the endpoint; this guards direct callers.
            throw new ArgumentException("Invalid allergen combination.", nameof(command));
        }

        var (outcome, row) = await ProductAllergenConfirmer.ConfirmOneAsync(
            store, index, timeProvider, actor, command.ProductId, allergens, bulk: false, cancellationToken);
        return outcome switch
        {
            AllergenConfirmOutcome.Confirmed => row!,
            AllergenConfirmOutcome.NotFound => throw new EntityNotFoundException("Product", command.ProductId.ToString()),
            // RequireDraft is false here, so a conforming store never refuses; fail loudly if one does.
            _ => throw new InvalidOperationException($"Unexpected allergen confirmation outcome {outcome}."),
        };
    }
}

/// <summary>
/// Use case: confirm a page of products' allergens at once (Admin and above). For each item, in request order, what
/// <see cref="ConfirmProductAllergensHandler"/> does (store, patch the in-memory catalogue, one audit row
/// <c>products.allergens-reviewed</c> per product, with <c>"bulk": true</c>, in the same commit), with one difference:
/// a product without an AI draft (<c>unclassified</c> at write time, checked by the store on the row it writes) is
/// <b>never</b> confirmed in bulk: it is skipped (nothing written, no audit row) and listed in <c>notDrafted</c>, so
/// "approve this page" cannot turn an undrafted product into "contains none of the 14". Unknown products are skipped and
/// listed in <c>notFound</c>. Each product is its own commit: a failure part-way keeps the products confirmed before it.
/// </summary>
public sealed class ConfirmProductAllergensBulkHandler(
    IProductAllergenStore store,
    CatalogueIndex index,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<ConfirmProductAllergensBulkResponse> HandleAsync(ConfirmProductAllergensBulkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();

        // The validator ran at the endpoint; these guard direct callers before anything is written.
        var items = request.Items ?? throw new ArgumentException("Items are required.", nameof(request));
        if (items.Count is 0 or > ConfirmProductAllergensBulkRequest.MaxItems
            || items.Any(i => i is null || i.ProductId == Guid.Empty)
            || ConfirmProductAllergensBulkRequestValidator.DuplicateIds(items).Count > 0)
        {
            throw new ArgumentException("Invalid bulk allergen confirmation.", nameof(request));
        }

        var planned = items.Select(i => (i.ProductId, Allergens: AllergenCodeList.ToFlags(i.Allergens))).ToList();
        if (planned.Any(p => !AllergenRules.IsValid(p.Allergens)))
        {
            throw new ArgumentException("Invalid allergen combination.", nameof(request));
        }

        var confirmed = new List<AllergenReviewRowDto>(planned.Count);
        var notFound = new List<Guid>();
        var notDrafted = new List<Guid>();
        foreach (var (productId, allergens) in planned)
        {
            var (outcome, row) = await ProductAllergenConfirmer.ConfirmOneAsync(
                store, index, timeProvider, actor, productId, allergens, bulk: true, cancellationToken);
            switch (outcome)
            {
                case AllergenConfirmOutcome.Confirmed:
                    confirmed.Add(row!);
                    break;
                case AllergenConfirmOutcome.NotFound:
                    notFound.Add(productId);
                    break;
                case AllergenConfirmOutcome.NotDrafted:
                    notDrafted.Add(productId);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected allergen confirmation outcome {outcome}.");
            }
        }

        return new ConfirmProductAllergensBulkResponse(confirmed, notFound, notDrafted);
    }
}

/// <summary>The one-product confirmation shared by the single and the bulk handler.</summary>
internal static class ProductAllergenConfirmer
{
    /// <summary>
    /// Asks the store to confirm the (valid, normalized) set and to write the audit row in the same commit (the payload
    /// is composed here, from the facts the store saw on the tracked product). The bulk path requires a draft: an
    /// <c>Unclassified</c> product is refused by the store. Only after a successful write is the in-memory catalogue
    /// patched. Returns the outcome and, when confirmed, the review row afterwards (null otherwise, nothing written).
    /// </summary>
    public static async Task<(AllergenConfirmOutcome Outcome, AllergenReviewRowDto? Row)> ConfirmOneAsync(
        IProductAllergenStore store,
        CatalogueIndex index,
        TimeProvider timeProvider,
        ActorContext actor,
        Guid productId,
        Allergen allergens,
        bool bulk,
        CancellationToken cancellationToken)
    {
        var result = await store.ConfirmAsync(
            new AllergenConfirmation(
                productId,
                allergens,
                actor.ActorId,
                timeProvider.GetUtcNow().UtcDateTime,
                RequireDraft: bulk,
                Audit: facts => BuildAuditEntry(actor, productId, facts, bulk)),
            cancellationToken);

        if (result.Outcome != AllergenConfirmOutcome.Confirmed)
        {
            return (result.Outcome, null);
        }

        var after = result.After
            ?? throw new InvalidOperationException("The allergen store confirmed a product without returning its row.");
        index.ApplyProductAllergens(productId, after.Allergens, isConfirmed: after.Status == ClassificationStatus.Confirmed);
        return (AllergenConfirmOutcome.Confirmed, AllergenReviewRowDto.From(after));
    }

    /// <summary>
    /// The <c>products.allergens-reviewed</c> audit row: target Product/id, the actor and ip, and details
    /// <c>{ old, new, statusBefore, draftConfidence[, bulk: true] }</c> (old = [] when there was no draft).
    /// </summary>
    internal static AuditEntry BuildAuditEntry(ActorContext actor, Guid productId, AllergenAuditFacts facts, bool bulk)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["old"] = facts.StatusBefore == ClassificationStatus.Unclassified ? Array.Empty<string>() : AllergenCode.ToCodes(facts.AllergensBefore),
            ["new"] = AllergenCode.ToCodes(facts.AllergensAfter),
            ["statusBefore"] = facts.StatusBefore.ToString(),
            ["draftConfidence"] = facts.DraftConfidence,
        };
        if (bulk)
        {
            payload["bulk"] = true;
        }

        return new AuditEntry(
            actor.ActorId,
            AuditActions.ProductAllergensReviewed,
            "Product",
            productId.ToString(),
            actor.Ip,
            System.Text.Json.JsonSerializer.Serialize(payload));
    }
}
