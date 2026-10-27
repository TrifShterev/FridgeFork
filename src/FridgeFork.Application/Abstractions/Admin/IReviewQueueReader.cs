using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// The admin review queue of catalogue translations (<c>GET /admin/review-queue</c>, Wave 2.2). Implemented by
/// domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>. Read-only.
/// <para>
/// The queue lists <b>catalogue</b> recipes only (<see cref="Origin.Catalogue"/>), one row per recipe, with the
/// state of its EN and FI translations. Bulgarian is the source and is never reviewed here. Soft-deleted recipes
/// (<c>Recipe.DeletedAt</c> set) are left out of the rows, the counts and every bulk target built on this filter.
/// </para>
/// </summary>
public interface IReviewQueueReader
{
    Task<ReviewQueuePage> GetPageAsync(ReviewQueueQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Review-queue filter. Every non-null field narrows the result (AND). Also used, minus <see cref="Status"/>, to
/// target bulk approvals (see <see cref="ApprovalTarget"/>).
/// </summary>
/// <param name="Lang">
/// The language <see cref="Status"/> applies to (<see cref="Language.En"/> or <see cref="Language.Fi"/>). When null,
/// a recipe matches <see cref="Status"/> if its EN <i>or</i> FI translation has it.
/// </param>
/// <param name="Status">Translation status to match (usually Draft or Reviewed); null = any.</param>
/// <param name="Course">Exact <see cref="Recipe.Course"/>; null = any.</param>
/// <param name="Cuisine">Exact cuisine code (lower-case); null = any.</param>
/// <param name="Classification">Exact <see cref="Recipe.ClassificationStatus"/>; null = any.</param>
/// <param name="Search">
/// Free text, at most 100 chars: an accent- and case-insensitive <i>contains</i> match (the database collation)
/// on the recipe's title in any language or its slug. Null or whitespace = no text filter. Must be passed as a
/// parameter (LIKE with escaped wildcards), never concatenated into SQL.
/// </param>
public sealed record ReviewQueueFilter(
    Language? Lang = null,
    TranslationStatus? Status = null,
    Course? Course = null,
    string? Cuisine = null,
    ClassificationStatus? Classification = null,
    string? Search = null);

/// <summary>One page of the queue.</summary>
/// <param name="Filter">The filter.</param>
/// <param name="Page">1-based page number (validated ≥ 1).</param>
/// <param name="PageSize">Page size (validated 1..100).</param>
public sealed record ReviewQueueQuery(ReviewQueueFilter Filter, int Page, int PageSize);

/// <summary>
/// A page of the queue. <see cref="Items"/> are ordered by Bulgarian title (database collation), then recipe id,
/// so paging is stable.
/// </summary>
/// <param name="Items">The page's rows.</param>
/// <param name="Page">Echo of the requested page.</param>
/// <param name="PageSize">Echo of the requested page size.</param>
/// <param name="TotalCount">Recipes matching the whole filter.</param>
/// <param name="CountsByStatus">
/// Number of <b>translations</b> (recipe × language, EN and FI only, or only <see cref="ReviewQueueFilter.Lang"/>
/// when set) per <see cref="TranslationStatus"/>, over the recipes matching every filter field <b>except</b>
/// <see cref="ReviewQueueFilter.Status"/>. Statuses with no translations may be absent or 0.
/// </param>
public sealed record ReviewQueuePage(
    IReadOnlyList<ReviewQueueItem> Items,
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyDictionary<TranslationStatus, int> CountsByStatus);

/// <summary>One recipe in the queue.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="Slug">Recipe slug.</param>
/// <param name="TitleBg">The Bulgarian (source) title.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Translations">The EN and FI translations that exist (Bulgarian excluded), ordered en, fi.</param>
/// <param name="UpdatedAt">The recipe's <c>UpdatedAt</c> (UTC).</param>
public sealed record ReviewQueueItem(
    Guid RecipeId,
    string Slug,
    string TitleBg,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    IReadOnlyList<ReviewQueueTranslation> Translations,
    DateTime UpdatedAt);

/// <summary>The state of one EN/FI translation in the queue.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Title">The translated title.</param>
/// <param name="Status">Review state.</param>
/// <param name="ReviewedAt">When it was approved (UTC), or null.</param>
public sealed record ReviewQueueTranslation(Language Lang, string Title, TranslationStatus Status, DateTime? ReviewedAt);
