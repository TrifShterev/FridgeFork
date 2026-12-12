using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Abstractions.Retailers;

/// <summary>
/// Shop hints of catalogue products: the search term per language (<c>ProductTranslations.ShopSearchTerm</c> +
/// <c>ShopSearchTermStatus</c>) and the typical pack (<c>Products.TypicalPack</c> + <c>TypicalPackStatus</c>). Drafted
/// offline by the importer (AI, <c>Draft</c>), reviewed by an Admin (<c>Reviewed</c>). <b>Users only ever see Reviewed
/// values.</b> Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Never EF types; reads are <c>AsNoTracking</c>.
/// </summary>
public interface IShopHintStore
{
    /// <summary>
    /// The <b>Reviewed</b> hints of <paramref name="productIds"/> in <paramref name="language"/>, in <b>one</b> query
    /// (used once per basket build): per product the <c>ShopSearchTerm</c> of its <paramref name="language"/>
    /// translation when <c>ShopSearchTermStatus</c> = Reviewed (else null), and its <c>TypicalPack</c> when
    /// <c>TypicalPackStatus</c> = Reviewed (else null). Products with neither are absent from the result. Draft values
    /// are <b>never</b> returned. An empty input returns an empty map without a query.
    /// </summary>
    /// <param name="productIds">The products (distinct; at most the shopping-list cap, 200 by default).</param>
    /// <param name="language">The retailer's search language.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyDictionary<Guid, ReviewedShopHints>> GetReviewedAsync(
        IReadOnlyCollection<Guid> productIds,
        Language language,
        CancellationToken cancellationToken);

    /// <summary>
    /// Admin review queue: a page of products (not soft-deleted) that have at least one hint in
    /// <see cref="ShopHintQuery.Status"/>: the search term of the <see cref="ShopHintQuery.Language"/> translation with
    /// that status, <b>or</b> a typical pack with that status. Ordered by how many shopping lists contain the product
    /// (<c>COUNT</c> of <c>ShoppingListItems</c> rows of the product, descending), then <c>ProductId</c>. Each row carries
    /// both hints as stored (any status, so the reviewer sees the whole product), plus the list count. One query for the
    /// page, one for <see cref="ShopHintPage.TotalCount"/>.
    /// <para><b>Search mode</b> (<see cref="ShopHintQuery.Search"/> not null; already trimmed, 1–100 chars): the page
    /// holds <b>every</b> product (not soft-deleted) whose <c>ExternalId</c> or <c>Name</c> of <b>any</b>
    /// <c>ProductTranslations</c> row (any language, any translation status) contains the search, case-insensitive
    /// (<c>ToLower().Contains</c>, as the allergen queue does), <b>with or without</b> hints. The status filter above is
    /// <b>not</b> applied. Ordering, paging and the row projection are the same (a product without hints has a null
    /// term, pack and statuses and empty <see cref="ShopHintRecord.Terms"/>).</para>
    /// </summary>
    Task<ShopHintPage> ListAsync(ShopHintQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: applies a review (<see cref="ShopHintReview"/>) to one product, in one unit of work, and returns the
    /// product's hints afterwards. Per hint:
    /// <list type="bullet">
    /// <item><b>Remove</b> (<c>RemoveShopSearchTerm</c> / <c>RemoveTypicalPack</c>): value and status become null.</item>
    /// <item><b>New value</b> (<c>ShopSearchTerm</c> / <c>TypicalPack</c> not null): stored, status =
    /// <c>Reviewed</c> when <c>Approve</c>, else <c>Draft</c>.</item>
    /// <item><b>Neither</b>: when <c>Approve</c> and a value exists, its status becomes <c>Reviewed</c>; otherwise
    /// unchanged.</item>
    /// </list>
    /// The search term lives on the product's <see cref="ShopHintReview.Language"/> translation row; when that row does
    /// not exist and the review touches the term, the outcome is <see cref="ShopHintReviewOutcome.TranslationMissing"/>
    /// and nothing is written. <see cref="ShopHintReviewOutcome.ProductNotFound"/> for an unknown or soft-deleted product.
    /// </summary>
    Task<ShopHintReviewResult> ReviewAsync(ShopHintReview review, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: applies a combined edit of one product's names, per-language shop search terms and typical pack
    /// (<see cref="CatalogueHintsUpdate"/>) in <b>one</b> unit of work (one <c>SaveChanges</c>; nothing is written unless
    /// the outcome is <see cref="CatalogueHintsUpdateOutcome.Done"/>). Reads that are not written are <c>AsNoTracking</c>.
    /// <para><b>Per <see cref="LanguageHintsUpdate"/></b> (each language at most once):</para>
    /// <list type="bullet">
    /// <item><b>Name</b> (not null; trimmed, 1–100 chars): on an existing <c>ProductTranslations</c> row, <c>Name</c> = the
    /// new name; <c>Status</c> stays <c>Source</c> when it is <c>Source</c> (the original language: BG for the imported
    /// catalogue, EN for <c>en:</c> products), any other status becomes <c>Reviewed</c>. When the language has no row, a
    /// row is inserted with the name, empty <c>Synonyms</c> and <c>Status</c> = <c>Reviewed</c> (or <c>Source</c> when
    /// the product has no <c>Source</c> row at all). Every changed row gets <c>UpdatedAt</c> = <c>NowUtc</c>; a name
    /// equal to the stored one with an unchanged status writes nothing for the name. <c>Synonyms</c> are never changed.</item>
    /// <item><b>Term</b>: the same rules as <see cref="ReviewAsync"/> on that language's row, applied after the name step
    /// (so a row created by the name in the same call can hold the term): <c>RemoveShopSearchTerm</c> → term and status
    /// null; <c>ShopSearchTerm</c> (trimmed, 1–80) → stored with status <c>Reviewed</c> when <c>Approve</c>, else
    /// <c>Draft</c>; neither → when <c>Approve</c> and a term exists its status becomes <c>Reviewed</c>, else unchanged.
    /// A new term for a language that has no row <b>and</b> no name in the same call →
    /// <see cref="CatalogueHintsUpdateOutcome.TranslationMissing"/> with <c>MissingLanguage</c>. Removing or approving
    /// on a missing row is a no-op.</item>
    /// </list>
    /// <para><b>Pack</b> (on <c>Products</c>): the same rules as <see cref="ReviewAsync"/> (<c>RemoveTypicalPack</c> →
    /// null; <c>TypicalPack</c> → stored, <c>Reviewed</c> when <c>Approve</c> else <c>Draft</c>; neither → approve an
    /// existing pack when <c>Approve</c>). <c>Products.UpdatedAt</c> = <c>NowUtc</c> when the pack changed.</para>
    /// <para><see cref="CatalogueHintsUpdateOutcome.ProductNotFound"/> for an unknown product id.</para>
    /// <para><b>Result</b> (only when Done): <c>NameChanges</c> = one entry per update whose <c>Name</c> was given (old
    /// name/status null for a created row), in <see cref="Language"/> order; <c>NamesAfter</c> = every translation row of
    /// the product afterwards as <see cref="CatalogueProductNameRow"/> (with synonyms and status), so the in-memory index
    /// can be patched without a read; <c>Hints</c> = the product's hints afterwards, like <see cref="ReviewAsync"/>, with
    /// <see cref="ShopHintRecord.ShopSearchTerm"/> of <see cref="CatalogueHintsUpdate.Language"/>, the real
    /// <c>ListCount</c> and <see cref="ShopHintRecord.Terms"/> filled for every language.</para>
    /// </summary>
    Task<CatalogueHintsUpdateResult> UpdateCatalogueHintsAsync(CatalogueHintsUpdate update, CancellationToken cancellationToken);
}

/// <summary>A product's reviewed hints (see <see cref="IShopHintStore.GetReviewedAsync"/>).</summary>
/// <param name="ShopSearchTerm">The reviewed search term in the requested language, or null.</param>
/// <param name="TypicalPack">The reviewed typical pack, or null.</param>
public sealed record ReviewedShopHints(string? ShopSearchTerm, Quantity? TypicalPack);

/// <summary>The review queue filter and page.</summary>
/// <param name="Language">The language whose search terms are reviewed.</param>
/// <param name="Status">The status to list (Draft for the queue); ignored when <paramref name="Search"/> is set.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1..100.</param>
/// <param name="Search">
/// A trimmed name/external-id search (1–100 chars), or null. When set, every matching product is listed, with or
/// without hints, and <paramref name="Status"/> is not applied (see <see cref="IShopHintStore.ListAsync"/>).
/// </param>
public sealed record ShopHintQuery(Language Language, ShopHintStatus Status, int Page, int PageSize, string? Search = null);

/// <summary>A page of the review queue.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Products matching the query.</param>
public sealed record ShopHintPage(IReadOnlyList<ShopHintRecord> Items, int TotalCount);

/// <summary>A product's hints as stored.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="ShopSearchTerm">The search term of the queried language, or null.</param>
/// <param name="ShopSearchTermStatus">Its status, or null when there is no term.</param>
/// <param name="TypicalPack">The typical pack, or null.</param>
/// <param name="TypicalPackStatus">Its status, or null when there is no pack.</param>
/// <param name="ListCount">How many shopping lists contain the product.</param>
public sealed record ShopHintRecord(
    Guid ProductId,
    string? ShopSearchTerm,
    ShopHintStatus? ShopSearchTermStatus,
    Quantity? TypicalPack,
    ShopHintStatus? TypicalPackStatus,
    int ListCount)
{
    /// <summary>
    /// The search term of <b>every</b> language that has one (any status), at most one per language. Filled by
    /// <see cref="IShopHintStore.ListAsync"/>, <see cref="IShopHintStore.ReviewAsync"/> and
    /// <see cref="IShopHintStore.UpdateCatalogueHintsAsync"/> (in the same queries as the rows: no extra round trip per row).
    /// </summary>
    public IReadOnlyList<ShopTermRecord> Terms { get; init; } = [];
}

/// <summary>A product's search term in one language, as stored.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Term">The term.</param>
/// <param name="Status">Its status.</param>
public sealed record ShopTermRecord(Language Lang, string Term, ShopHintStatus Status);

/// <summary>An admin's review of one product's hints (see <see cref="IShopHintStore.ReviewAsync"/>).</summary>
/// <param name="ProductId">The product (from the URL).</param>
/// <param name="Language">The language of the search term.</param>
/// <param name="ShopSearchTerm">A new term (trimmed, 1–80 chars), or null to leave it.</param>
/// <param name="RemoveShopSearchTerm">Clear the term.</param>
/// <param name="TypicalPack">A new pack (a single amount &gt; 0), or null to leave it.</param>
/// <param name="RemoveTypicalPack">Clear the pack.</param>
/// <param name="Approve">Mark the (new or existing) values Reviewed.</param>
/// <param name="NowUtc">Now (UTC), for <c>UpdatedAt</c>.</param>
public sealed record ShopHintReview(
    Guid ProductId,
    Language Language,
    string? ShopSearchTerm,
    bool RemoveShopSearchTerm,
    Quantity? TypicalPack,
    bool RemoveTypicalPack,
    bool Approve,
    DateTime NowUtc);

/// <summary>How a review ended.</summary>
public enum ShopHintReviewOutcome
{
    /// <summary>Applied.</summary>
    Done = 0,

    /// <summary>No such product. Maps to 404.</summary>
    ProductNotFound = 1,

    /// <summary>The product has no translation row in the language, so it cannot hold a search term. Maps to 409 <c>product-translation-missing</c>.</summary>
    TranslationMissing = 2,
}

/// <summary>The result of <see cref="IShopHintStore.ReviewAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Hints">The product's hints afterwards (the term of the review's language), or null unless <see cref="ShopHintReviewOutcome.Done"/>.</param>
public sealed record ShopHintReviewResult(ShopHintReviewOutcome Outcome, ShopHintRecord? Hints);

/// <summary>A combined admin edit of one product (see <see cref="IShopHintStore.UpdateCatalogueHintsAsync"/>).</summary>
/// <param name="ProductId">The product (from the URL).</param>
/// <param name="Language">The language of <see cref="ShopHintRecord.ShopSearchTerm"/> in the returned hints.</param>
/// <param name="Languages">Per-language edits (each language at most once; may be empty).</param>
/// <param name="TypicalPack">A new pack (a single amount &gt; 0), or null to leave it.</param>
/// <param name="RemoveTypicalPack">Clear the pack.</param>
/// <param name="Approve">Mark the given terms (or, for an entry without a term, its existing term) and the pack Reviewed.</param>
/// <param name="NowUtc">Now (UTC), for <c>UpdatedAt</c>.</param>
public sealed record CatalogueHintsUpdate(
    Guid ProductId,
    Language Language,
    IReadOnlyList<LanguageHintsUpdate> Languages,
    Quantity? TypicalPack,
    bool RemoveTypicalPack,
    bool Approve,
    DateTime NowUtc);

/// <summary>One language of a <see cref="CatalogueHintsUpdate"/>.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Name">A new name (trimmed, 1–100 chars), or null to leave it.</param>
/// <param name="ShopSearchTerm">A new search term (trimmed, 1–80 chars), or null to leave it.</param>
/// <param name="RemoveShopSearchTerm">Clear the term (never together with a term).</param>
public sealed record LanguageHintsUpdate(Language Lang, string? Name, string? ShopSearchTerm, bool RemoveShopSearchTerm);

/// <summary>How a combined edit ended.</summary>
public enum CatalogueHintsUpdateOutcome
{
    /// <summary>Applied.</summary>
    Done = 0,

    /// <summary>No such product. Maps to 404.</summary>
    ProductNotFound = 1,

    /// <summary>A new term for a language with no translation row and no name in the call. Maps to 409 <c>product-translation-missing</c>.</summary>
    TranslationMissing = 2,
}

/// <summary>One name change of a combined edit, for the audit log.</summary>
/// <param name="Lang">The language.</param>
/// <param name="OldName">The name before, or null when the row was created.</param>
/// <param name="NewName">The name after.</param>
/// <param name="OldStatus">The translation status before, or null when the row was created.</param>
/// <param name="NewStatus">The translation status after.</param>
public sealed record ProductNameChange(
    Language Lang,
    string? OldName,
    string NewName,
    TranslationStatus? OldStatus,
    TranslationStatus NewStatus);

/// <summary>The result of <see cref="IShopHintStore.UpdateCatalogueHintsAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="MissingLanguage">With <see cref="CatalogueHintsUpdateOutcome.TranslationMissing"/>: the first language lacking a row.</param>
/// <param name="NameChanges">One entry per given name; empty unless Done.</param>
/// <param name="NamesAfter">Every translation row of the product afterwards; empty unless Done.</param>
/// <param name="Hints">The product's hints afterwards; null unless Done.</param>
public sealed record CatalogueHintsUpdateResult(
    CatalogueHintsUpdateOutcome Outcome,
    Language? MissingLanguage,
    IReadOnlyList<ProductNameChange> NameChanges,
    IReadOnlyList<CatalogueProductNameRow> NamesAfter,
    ShopHintRecord? Hints);
