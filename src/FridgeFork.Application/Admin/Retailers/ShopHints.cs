using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Admin.Retailers;

// ---------------------------------------------------------------- Contracts

/// <summary>The input of <c>GET /api/v1/admin/shop-hints</c> (the review queue, or a catalogue search).</summary>
/// <param name="Lang">The language whose search terms are reviewed.</param>
/// <param name="Status">The status to list (default <c>draft</c>); ignored when <paramref name="Q"/> is given.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
/// <param name="Q">
/// A name search in any language (or the external id), 1–100 characters of plain text, or null. When given, every
/// product matching it is listed, with or without hints, and <paramref name="Status"/> is not applied.
/// </param>
public sealed record ShopHintQueueQuery(Language Lang, ShopHintStatus? Status, int? Page, int? PageSize, string? Q = null)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;
}

/// <summary>Rules for <see cref="ShopHintQueueQuery"/>.</summary>
public sealed class ShopHintQueueQueryValidator : AbstractValidator<ShopHintQueueQuery>
{
    public ShopHintQueueQueryValidator()
    {
        RuleFor(q => q.Lang).IsInEnum();
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Q).Cascade(CascadeMode.Stop)
            .Must(q => q!.Trim().Length <= ShopHintQueueQuery.MaxSearchLength)
            .WithMessage($"'q' must be at most {ShopHintQueueQuery.MaxSearchLength} characters.")
            .PlainTextLine()
            .When(q => !string.IsNullOrWhiteSpace(q.Q));
        RuleFor(q => q.Page).InclusiveBetween(1, 100_000).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, ShopHintQueueQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>
/// A product's names, for the reviewer: the stored name in each language whatever its translation status (null where the
/// product has none in that language).
/// </summary>
/// <param name="Bg">Bulgarian.</param>
/// <param name="En">English.</param>
/// <param name="Fi">Finnish.</param>
public sealed record ProductNamesDto(string? Bg, string? En, string? Fi);

/// <summary>A product's shop hints as stored (any status).</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Name">The product name in the queried language (the source name when it has none there), or null when the catalogue does not know it.</param>
/// <param name="Names">The product's names in every language.</param>
/// <param name="Category">The product group, or null when the catalogue does not know it.</param>
/// <param name="ShopSearchTerm">The search term in the queried language, or null.</param>
/// <param name="ShopSearchTermStatus"><c>draft</c> or <c>reviewed</c>; null when there is no term.</param>
/// <param name="TypicalPack">The typical pack, or null.</param>
/// <param name="TypicalPackStatus"><c>draft</c> or <c>reviewed</c>; null when there is no pack.</param>
/// <param name="ListCount">How many shopping lists contain the product.</param>
/// <param name="Terms">The search term (with its status) in every language, any status.</param>
public sealed record ShopHintDto(
    Guid ProductId,
    string? Name,
    ProductNamesDto Names,
    ProductCategory? Category,
    string? ShopSearchTerm,
    ShopHintStatus? ShopSearchTermStatus,
    QuantityDto? TypicalPack,
    ShopHintStatus? TypicalPackStatus,
    int ListCount,
    ShopSearchTermsDto Terms)
{
    internal static ShopHintDto From(ShopHintRecord record, CatalogueData catalogue, Language language)
    {
        catalogue.Products.TryGetValue(record.ProductId, out var product);
        catalogue.ProductRows.TryGetValue(record.ProductId, out var row);

        // The reviewer sees every stored name (any translation status, e.g. an unreviewed machine draft), so a product
        // found by a draft name shows that name; users only ever see the shown names of the index.
        string? NameOf(Language lang) =>
            row?.Names.FirstOrDefault(n => n.Lang == lang && !string.IsNullOrWhiteSpace(n.Name))?.Name;
        return new ShopHintDto(
            record.ProductId,
            product?.NameIn(language),
            new ProductNamesDto(NameOf(Language.Bg), NameOf(Language.En), NameOf(Language.Fi)),
            product?.Category,
            record.ShopSearchTerm,
            record.ShopSearchTermStatus,
            record.TypicalPack is null ? null : QuantityDto.From(record.TypicalPack),
            record.TypicalPackStatus,
            record.ListCount,
            ShopSearchTermsDto.From(record.Terms));
    }
}

/// <summary>A product's search term in one language.</summary>
/// <param name="Term">The term.</param>
/// <param name="Status"><c>draft</c> or <c>reviewed</c>.</param>
public sealed record ShopSearchTermDto(string Term, ShopHintStatus Status);

/// <summary>A product's search terms per language (null where it has none).</summary>
/// <param name="Bg">Bulgarian.</param>
/// <param name="En">English.</param>
/// <param name="Fi">Finnish.</param>
public sealed record ShopSearchTermsDto(ShopSearchTermDto? Bg, ShopSearchTermDto? En, ShopSearchTermDto? Fi)
{
    internal static ShopSearchTermsDto From(IReadOnlyList<ShopTermRecord> terms)
    {
        ShopSearchTermDto? Of(Language lang) =>
            terms.FirstOrDefault(t => t.Lang == lang && !string.IsNullOrWhiteSpace(t.Term)) is { } t ? new ShopSearchTermDto(t.Term, t.Status) : null;
        return new ShopSearchTermsDto(Of(Language.Bg), Of(Language.En), Of(Language.Fi));
    }
}

/// <summary>A page of the shop-hint review queue (or of a catalogue search).</summary>
/// <param name="Items">Products with a hint in the status (or, with <c>q</c>, every product matching it, with or without hints), most listed first.</param>
/// <param name="Lang">The queried language.</param>
/// <param name="Status">The queried status (default <c>draft</c>); not applied when <c>q</c> was given.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Products matching the query.</param>
public sealed record ShopHintPageResponse(
    IReadOnlyList<ShopHintDto> Items,
    Language Lang,
    ShopHintStatus Status,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>
/// An admin's review of one product's shop hints (<c>PUT /api/v1/admin/products/{id}/shop-hints</c>). At least one of
/// the fields below must ask for something.
/// </summary>
/// <param name="Lang">The language of the search term.</param>
/// <param name="ShopSearchTerm">A new search term, 1–80 characters of one-line plain text (trimmed), or null to leave it.</param>
/// <param name="RemoveShopSearchTerm">Clear the term (not together with <c>shopSearchTerm</c>).</param>
/// <param name="TypicalPack">A new typical pack: a single amount above 0 in a real unit (no range, not "to taste"), or null to leave it.</param>
/// <param name="RemoveTypicalPack">Clear the pack (not together with <c>typicalPack</c>).</param>
/// <param name="Approve">Mark the new or existing values <c>reviewed</c>; without it new values are stored as <c>draft</c>.</param>
public sealed record ReviewShopHintsRequest(
    [property: System.Text.Json.Serialization.JsonRequired] Language Lang,
    string? ShopSearchTerm,
    bool RemoveShopSearchTerm,
    QuantityDto? TypicalPack,
    bool RemoveTypicalPack,
    bool Approve);

/// <summary>Rules for <see cref="ReviewShopHintsRequest"/>.</summary>
public sealed class ReviewShopHintsRequestValidator : AbstractValidator<ReviewShopHintsRequest>
{
    public const int MaxTermLength = 80;

    public ReviewShopHintsRequestValidator()
    {
        RuleFor(r => r.Lang).IsInEnum();
        RuleFor(r => r.ShopSearchTerm).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("'shopSearchTerm' must not be empty.")
            .When(r => r.ShopSearchTerm is not null);
        RuleFor(r => r.ShopSearchTerm).Must(t => t!.Trim().Length <= MaxTermLength)
            .WithMessage($"'shopSearchTerm' must be at most {MaxTermLength} characters.").PlainTextLine()
            .When(r => r.ShopSearchTerm is not null);
        RuleFor(r => r.RemoveShopSearchTerm).Equal(false)
            .WithMessage("Give either 'shopSearchTerm' or 'removeShopSearchTerm', not both.")
            .When(r => r.ShopSearchTerm is not null);
        RuleFor(r => r.RemoveTypicalPack).Equal(false)
            .WithMessage("Give either 'typicalPack' or 'removeTypicalPack', not both.")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.Unit).IsInEnum()
            .Must(unit => unit is not (Unit.Unspecified or Unit.ToTaste))
            .WithMessage("'typicalPack.unit' must be a real unit (not unspecified or to taste).")
            .OverridePropertyName("typicalPack.unit")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.Amount).NotNull().GreaterThan(0m).LessThanOrEqualTo(QuantityDtoValidator.MaxAmount)
            .OverridePropertyName("typicalPack.amount")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.AmountMax).Null().WithMessage("'typicalPack' must be a single amount, not a range.")
            .OverridePropertyName("typicalPack.amountMax")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r)
            .Must(r => r.ShopSearchTerm is not null || r.RemoveShopSearchTerm || r.TypicalPack is not null || r.RemoveTypicalPack || r.Approve)
            .WithMessage("Nothing to do: give a term, a pack, a removal or 'approve'.")
            .OverridePropertyName("approve");
    }
}

/// <summary>A review: the route's product and the body.</summary>
/// <param name="ProductId">The product (route).</param>
/// <param name="Body">The review.</param>
public sealed record ReviewShopHintsCommand(Guid ProductId, ReviewShopHintsRequest Body);

/// <summary>Rules for <see cref="ReviewShopHintsCommand"/> (the body is validated on its own).</summary>
public sealed class ReviewShopHintsCommandValidator : AbstractValidator<ReviewShopHintsCommand>
{
    public ReviewShopHintsCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

// ---------------------------------------------------------------- Handlers

/// <summary>
/// Use case: the shop-hint review queue (Admin and above): products with a search term in <c>lang</c> or a typical pack
/// in <c>status</c> (default <c>draft</c>), most-listed first, with every name for the reviewer. With a search
/// (<c>q</c>, trimmed, not blank) it lists every product (not soft-deleted) whose external id or name in any language
/// contains it, case-insensitive, with or without hints, and the status filter is not applied; ordering and paging stay
/// the same. This is how an admin reaches a product that has no hints yet.
/// </summary>
public sealed class ListShopHintsHandler(IShopHintStore store, CatalogueIndex index, ICurrentUser caller)
{
    public async Task<ShopHintPageResponse> HandleAsync(ShopHintQueueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var status = query.Status ?? ShopHintStatus.Draft;
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? ShopHintQueueQuery.DefaultPageSize;
        var search = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var result = await store.ListAsync(new ShopHintQuery(query.Lang, status, page, pageSize, search), cancellationToken);
        var catalogue = index.Current;
        return new ShopHintPageResponse(
            [.. result.Items.Select(item => ShopHintDto.From(item, catalogue, query.Lang))],
            query.Lang,
            status,
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>
/// Use case: approve or edit one product's shop hints (Admin and above). Only <c>reviewed</c> values ever reach users. 404
/// unknown product; 409 <c>product-translation-missing</c> when the product has no translation in <c>lang</c> and the
/// review touches the term. Audited (<c>products.shop-hints-reviewed</c>). A changed pack marks the nutrition of the
/// product's recipes stale (<see cref="ShopHintPacks"/>).
/// </summary>
public sealed class ReviewShopHintsHandler(
    IShopHintStore store,
    CatalogueIndex index,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    NutritionStaleMarker? nutrition = null)
{
    public async Task<ShopHintDto> HandleAsync(ReviewShopHintsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var body = command.Body;
        var term = body.ShopSearchTerm?.Trim();
        var pack = body.TypicalPack is { Amount: { } amount } dto ? new Quantity(amount, null, dto.Unit) : null;
        var result = await store.ReviewAsync(
            new ShopHintReview(
                command.ProductId,
                body.Lang,
                term,
                body.RemoveShopSearchTerm,
                pack,
                body.RemoveTypicalPack,
                body.Approve,
                timeProvider.GetUtcNow().UtcDateTime),
            cancellationToken);

        switch (result.Outcome)
        {
            case ShopHintReviewOutcome.Done when result.Hints is not null:
                break;
            case ShopHintReviewOutcome.TranslationMissing:
                throw new StateConflictException(RetailerProblemCodes.ProductTranslationMissing, "The product has no translation in this language.");
            default:
                throw new EntityNotFoundException("Product", command.ProductId.ToString());
        }

        if (nutrition is not null && ShopHintPacks.MayHaveChanged(pack, body.RemoveTypicalPack, body.Approve, result.Hints.TypicalPack))
        {
            await nutrition.MarkByProductsAsync([command.ProductId]);
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.ProductShopHintsReviewed,
                "Product",
                command.ProductId.ToString(),
                actor.Ip,
                System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["lang"] = body.Lang.ToCode(),
                    ["shopSearchTerm"] = term,
                    ["removeShopSearchTerm"] = body.RemoveShopSearchTerm,
                    ["typicalPackAmount"] = pack?.Amount,
                    ["typicalPackUnit"] = pack?.Unit.ToString(),
                    ["removeTypicalPack"] = body.RemoveTypicalPack,
                    ["approve"] = body.Approve,
                    ["shopSearchTermStatus"] = result.Hints.ShopSearchTermStatus?.ToString(),
                    ["typicalPackStatus"] = result.Hints.TypicalPackStatus?.ToString(),
                })),
            cancellationToken);

        return ShopHintDto.From(result.Hints, index.Current, body.Lang);
    }
}

/// <summary>
/// When a hint change can alter a nutrition input. The calculator converts "1 packet", "1 can" and the like with
/// <c>Product.TypicalPack</c>, but only while its status is Reviewed, so storing, removing or approving a pack matters.
/// </summary>
internal static class ShopHintPacks
{
    /// <summary>True for a new pack, a removed pack, or an approval of a product that has a pack (marking once too often only repeats a calculation).</summary>
    public static bool MayHaveChanged(Quantity? pack, bool removed, bool approve, Quantity? packAfter) =>
        pack is not null || removed || (approve && packAfter is not null);
}
