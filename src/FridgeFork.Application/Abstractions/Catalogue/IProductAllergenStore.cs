using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Catalogue;

/// <summary>
/// The admin allergen review of catalogue products (<c>Products.Allergens</c>, <c>AllergenStatus</c>,
/// <c>AllergensReviewedAt</c>/<c>By</c>, <c>AllergenDraftConfidence</c>/<c>Reason</c>). Drafted offline by the importer
/// (AI, <c>Suggested</c>), confirmed by an Admin (<c>Confirmed</c>). <b>Users only ever see Confirmed values</b> (through
/// <see cref="ICatalogueReader"/>); this store is for the reviewer only. Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>. Never EF types; reads
/// are <c>AsNoTracking</c>.
/// </summary>
public interface IProductAllergenStore
{
    /// <summary>
    /// The review queue: one page of products (any <see cref="ProductStatus"/>) filtered by
    /// <see cref="AllergenReviewQuery"/>:
    /// <list type="bullet">
    /// <item><b>Status</b>: <c>Unclassified</c> → <c>AllergenStatus = Unclassified</c>; <c>Suggested</c> →
    /// <c>Suggested</c> (or <c>Source</c>, which allergens never use); <c>Confirmed</c> → <c>Confirmed</c>;
    /// <c>Pending</c> → anything but <c>Confirmed</c>; <c>All</c> → no filter.</item>
    /// <item><b>Confidence</b>: <c>Low</c>/<c>High</c> → <c>AllergenDraftConfidence</c> equals <c>"low"</c>/<c>"high"</c>
    /// (rows without a draft note are excluded); <c>Any</c> → no filter.</item>
    /// <item><b>Search</b> (trimmed, 1–100 chars, or null): a case-insensitive substring of any
    /// <c>ProductTranslations.Name</c> of the product (any language, any translation status) or of
    /// <c>Products.ExternalId</c>. Parameterized (<c>EF.Functions.Like</c> with <c>%</c>, <c>_</c>, <c>[</c> escaped, or
    /// <c>Contains</c>); never SQL built from strings.</item>
    /// </list>
    /// <b>Usage</b> (<see cref="AllergenReviewRecord.UsageCount"/>) = the number of <c>RecipeIngredients</c> rows of the
    /// product whose recipe is not soft-deleted (<c>Recipe.DeletedAt</c> null), any visibility and origin.
    /// <b>Order</b>: <see cref="AllergenReviewSort.Usage"/> → usage descending, then <c>ProductId</c>;
    /// <see cref="AllergenReviewSort.LowFirst"/> → rows whose <c>AllergenDraftConfidence</c> is <c>"low"</c> first, then
    /// the rest, each group by usage descending, then <c>ProductId</c>. One query for the page (names projected in the same
    /// query, no per-row round trip), one for <see cref="AllergenReviewPage.TotalCount"/>.
    /// </summary>
    Task<AllergenReviewPage> ListAsync(AllergenReviewQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Admin: confirms one product's allergens <b>and writes its audit row in the same unit of work</b> (one
    /// <c>SaveChangesAsync</c>, so the product is never confirmed without its audit row, and the audit row never exists
    /// without the confirmation). In order:
    /// <list type="number">
    /// <item>Load the product <b>tracked</b> by <see cref="AllergenConfirmation.ProductId"/> (any <see cref="ProductStatus"/>).
    /// None → return <see cref="AllergenConfirmOutcome.NotFound"/> with <c>AllergensBefore</c> = <see cref="Allergen.None"/>,
    /// <c>StatusBefore</c> = <see cref="ClassificationStatus.Unclassified"/>, <c>After</c> = null. Nothing written; the
    /// audit factory is <b>not</b> called.</item>
    /// <item>Remember <c>before = product.Allergens</c> and <c>statusBefore = product.AllergenStatus</c> (as loaded by
    /// this tracked read, never from an earlier query).</item>
    /// <item>If <see cref="AllergenConfirmation.RequireDraft"/> is true and <c>statusBefore</c> is
    /// <see cref="ClassificationStatus.Unclassified"/> → return <see cref="AllergenConfirmOutcome.NotDrafted"/> with
    /// <c>AllergensBefore</c> = before, <c>StatusBefore</c> = statusBefore, <c>After</c> = null. Nothing written (no
    /// change to the product, no <c>SaveChangesAsync</c>); the audit factory is <b>not</b> called. Every other status
    /// (<c>Suggested</c>, <c>Source</c>, <c>Confirmed</c>) proceeds. With <c>RequireDraft</c> false every status
    /// proceeds.</item>
    /// <item>Call <see cref="Product.ConfirmAllergens"/>(<see cref="AllergenConfirmation.Allergens"/>,
    /// <see cref="AllergenConfirmation.ReviewedBy"/>, <see cref="AllergenConfirmation.NowUtc"/>) (it normalizes, keeps the
    /// draft note, sets Confirmed) and set <c>Products.UpdatedAt</c> = <c>NowUtc</c>. Always writes, also when the set is
    /// unchanged (re-stamps the reviewer). The caller has already validated the set (<see cref="AllergenRules.IsValid"/>),
    /// so <c>ConfirmAllergens</c> does not throw for valid input.</item>
    /// <item>Call <see cref="AllergenConfirmation.Audit"/> exactly once with
    /// <c>new AllergenAuditFacts(before, statusBefore, product.Allergens, product.AllergenDraftConfidence)</c> (the values
    /// on the tracked product <b>after</b> <c>ConfirmAllergens</c>) and add the returned <see cref="AuditEntry"/> to the
    /// <b>same</b> context: <c>db.AuditLogs.Add(new AuditLog { ActorId = e.ActorId, Action = e.Action, TargetType =
    /// e.TargetType, TargetId = e.TargetId, Ip = e.Ip, DetailsJson = e.DetailsJson, At = confirmation.NowUtc })</c>.
    /// Store the entry's fields verbatim (the Application composes the payload; the store never builds or changes it).
    /// If the factory throws, nothing is saved and the exception propagates.</item>
    /// <item>One <c>SaveChangesAsync</c> for both rows (the product update and the audit insert).</item>
    /// <item>Return <see cref="AllergenConfirmOutcome.Confirmed"/> with <c>AllergensBefore</c> = before,
    /// <c>StatusBefore</c> = statusBefore and <see cref="AllergenConfirmResult.After"/> = the product's review row
    /// afterwards, with the real usage count and names (as <see cref="ListAsync"/> would return it).</item>
    /// </list>
    /// Never uses <see cref="IAuditLogWriter"/> (that commits on its own unit of work).
    /// </summary>
    Task<AllergenConfirmResult> ConfirmAsync(AllergenConfirmation confirmation, CancellationToken cancellationToken);
}

/// <summary>Which review status to list.</summary>
public enum AllergenReviewStatusFilter
{
    /// <summary>Every product.</summary>
    All = 0,

    /// <summary>No draft and no review yet.</summary>
    Unclassified = 1,

    /// <summary>An AI draft waiting for review.</summary>
    Suggested = 2,

    /// <summary>Confirmed by a reviewer (or imported reviewed data).</summary>
    Confirmed = 3,

    /// <summary>Not confirmed yet: unclassified or suggested.</summary>
    Pending = 4,
}

/// <summary>Which draft confidence to list.</summary>
public enum AllergenConfidenceFilter
{
    /// <summary>No filter.</summary>
    Any = 0,

    /// <summary>Drafts the AI marked <c>low</c>.</summary>
    Low = 1,

    /// <summary>Drafts the AI marked <c>high</c>.</summary>
    High = 2,
}

/// <summary>The order of the review queue.</summary>
public enum AllergenReviewSort
{
    /// <summary>Most-used products first.</summary>
    Usage = 0,

    /// <summary>Low-confidence drafts first, then by usage.</summary>
    LowFirst = 1,
}

/// <summary>The review queue filter and page (see <see cref="IProductAllergenStore.ListAsync"/>).</summary>
/// <param name="Status">The status filter.</param>
/// <param name="Confidence">The draft confidence filter.</param>
/// <param name="Search">A trimmed name/external-id search (1–100 chars), or null.</param>
/// <param name="Sort">The order.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1..100.</param>
public sealed record AllergenReviewQuery(
    AllergenReviewStatusFilter Status,
    AllergenConfidenceFilter Confidence,
    string? Search,
    AllergenReviewSort Sort,
    int Page,
    int PageSize);

/// <summary>A page of the review queue.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Products matching the filters.</param>
public sealed record AllergenReviewPage(IReadOnlyList<AllergenReviewRecord> Items, int TotalCount);

/// <summary>A product's allergen state as stored (for the reviewer only: it includes AI drafts).</summary>
/// <param name="ProductId"><c>Products.Id</c>.</param>
/// <param name="ExternalId"><c>Products.ExternalId</c> (null for products that were not imported).</param>
/// <param name="NameBg">The Bulgarian name (<c>ProductTranslations.Name</c>, any status), or null.</param>
/// <param name="NameEn">The English name, or null.</param>
/// <param name="NameFi">The Finnish name, or null.</param>
/// <param name="UsageCount">Ingredient lines of non-deleted recipes that use the product.</param>
/// <param name="Allergens"><c>Products.Allergens</c> as stored, whatever the status (the draft for Suggested).</param>
/// <param name="Status"><c>Products.AllergenStatus</c>.</param>
/// <param name="DraftConfidence"><c>Products.AllergenDraftConfidence</c> (<c>"high"</c>/<c>"low"</c>), or null.</param>
/// <param name="DraftReason"><c>Products.AllergenDraftReason</c> (plain text, ≤ 200), or null.</param>
/// <param name="ReviewedAt"><c>Products.AllergensReviewedAt</c> (UTC), or null.</param>
public sealed record AllergenReviewRecord(
    Guid ProductId,
    string? ExternalId,
    string? NameBg,
    string? NameEn,
    string? NameFi,
    int UsageCount,
    Allergen Allergens,
    ClassificationStatus Status,
    string? DraftConfidence,
    string? DraftReason,
    DateTime? ReviewedAt);

/// <summary>An admin's confirmation of one product's allergens (see <see cref="IProductAllergenStore.ConfirmAsync"/>).</summary>
/// <param name="ProductId">The product (from the URL or the bulk item).</param>
/// <param name="Allergens">The normalized, valid set (<see cref="Allergen.None"/> = contains none of the 14).</param>
/// <param name="ReviewedBy">The admin's user id (from the access token).</param>
/// <param name="NowUtc">Now (UTC): <c>AllergensReviewedAt</c>, <c>Products.UpdatedAt</c> and the audit row's <c>At</c>.</param>
/// <param name="RequireDraft">
/// True (bulk "approve this page"): refuse a product whose stored <c>AllergenStatus</c> is
/// <see cref="ClassificationStatus.Unclassified"/> (no AI draft to approve) with
/// <see cref="AllergenConfirmOutcome.NotDrafted"/>, writing nothing. The check is made by the store on the tracked
/// product it is about to write. False (single-product review): any status may be confirmed.
/// </param>
/// <param name="Audit">
/// Builds the audit row from the facts the store saw on the tracked product. Called by the store exactly once, only when
/// it is about to save a confirmation (never for <see cref="AllergenConfirmOutcome.NotFound"/> or
/// <see cref="AllergenConfirmOutcome.NotDrafted"/>); the returned entry is inserted in the same <c>SaveChangesAsync</c>
/// as the product update, with <c>At</c> = <see cref="NowUtc"/>.
/// </param>
public sealed record AllergenConfirmation(
    Guid ProductId,
    Allergen Allergens,
    Guid ReviewedBy,
    DateTime NowUtc,
    bool RequireDraft,
    Func<AllergenAuditFacts, AuditEntry> Audit);

/// <summary>What the store saw while confirming, for the audit row (see <see cref="AllergenConfirmation.Audit"/>).</summary>
/// <param name="AllergensBefore"><c>Products.Allergens</c> as loaded, before <c>ConfirmAllergens</c> (the draft, if any).</param>
/// <param name="StatusBefore"><c>Products.AllergenStatus</c> as loaded, before <c>ConfirmAllergens</c>.</param>
/// <param name="AllergensAfter"><c>Products.Allergens</c> after <c>ConfirmAllergens</c> (normalized, what is saved).</param>
/// <param name="DraftConfidence"><c>Products.AllergenDraftConfidence</c> after <c>ConfirmAllergens</c> (kept; <c>"high"</c>/<c>"low"</c>), or null.</param>
public sealed record AllergenAuditFacts(
    Allergen AllergensBefore,
    ClassificationStatus StatusBefore,
    Allergen AllergensAfter,
    string? DraftConfidence);

/// <summary>How <see cref="IProductAllergenStore.ConfirmAsync"/> ended.</summary>
public enum AllergenConfirmOutcome
{
    /// <summary>The product was confirmed and its audit row written (one commit).</summary>
    Confirmed = 0,

    /// <summary>No such product. Nothing written.</summary>
    NotFound = 1,

    /// <summary>
    /// <see cref="AllergenConfirmation.RequireDraft"/> was true and the product had no draft (<c>Unclassified</c>).
    /// Nothing written.
    /// </summary>
    NotDrafted = 2,
}

/// <summary>The result of <see cref="IProductAllergenStore.ConfirmAsync"/>.</summary>
/// <param name="Outcome">Confirmed, or why nothing was written.</param>
/// <param name="AllergensBefore"><c>Products.Allergens</c> as loaded (None when not found).</param>
/// <param name="StatusBefore"><c>Products.AllergenStatus</c> as loaded (Unclassified when not found).</param>
/// <param name="After">The product's review row afterwards when <see cref="AllergenConfirmOutcome.Confirmed"/>; otherwise null.</param>
public sealed record AllergenConfirmResult(
    AllergenConfirmOutcome Outcome,
    Allergen AllergensBefore,
    ClassificationStatus StatusBefore,
    AllergenReviewRecord? After);
