using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// The admin review queue of catalogue translations (<c>GET /admin/review-queue</c>, Wave 2.2). Implemented by
/// domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>. Read-only.
/// <para>
/// The queue lists <b>catalogue</b> recipes only (<see cref="Origin.Catalogue"/>), one row per recipe, with the
/// state of its non-source translations. The source translation (status Source: Bg for the original catalogue, En for
/// imported English recipes) is never reviewed here. Soft-deleted recipes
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
/// The language <see cref="Status"/> applies to (any of Bg, En, Fi). When null,
/// a recipe matches <see cref="Status"/> if any of its translations has it (Source rows only match Status = Source).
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
    string? Search = null)
{
    /// <summary>
    /// Cooking time lower bound in minutes, <b>inclusive</b>, on <see cref="Recipe.Minutes"/> (total = prep + cook);
    /// null = any. Validated to 1..1440, and ≤ <see cref="MaxMinutes"/> when both are set.
    /// <para>
    /// Semantics (the same as the in-memory <see cref="FridgeFork.Application.Common.CookingTimeRange"/>): when <b>either</b> bound is set,
    /// a recipe matches only if <c>Minutes &gt; 0</c> (0 = unknown time is excluded) and
    /// <c>(MinMinutes is null || Minutes &gt;= MinMinutes) &amp;&amp; (MaxMinutes is null || Minutes &lt;= MaxMinutes)</c>.
    /// With both null there is no time filter. Like every field here except <see cref="Status"/>, it applies to the
    /// rows, the <see cref="ReviewQueuePage.CountsByStatus"/> <b>and</b> every bulk target built on this filter
    /// (<see cref="ApprovalTarget.Filter"/>: preview count, approve, unapprove), so "approve all matching" respects it.
    /// The filter is serialized with the rest into <c>ApprovalBatch.FilterJson</c> (camelCase <c>minMinutes</c>,
    /// <c>maxMinutes</c>).
    /// </para>
    /// </summary>
    public int? MinMinutes { get; init; }

    /// <summary>
    /// Cooking time upper bound in minutes, <b>inclusive</b>, on <see cref="Recipe.Minutes"/>; null = any (validated
    /// 1..1440, ≥ <see cref="MinMinutes"/> when both are set). See <see cref="MinMinutes"/> for the full semantics,
    /// including the exclusion of <c>Minutes = 0</c> when any bound is set.
    /// </summary>
    public int? MaxMinutes { get; init; }
}

/// <summary>One page of the queue.</summary>
/// <param name="Filter">The filter.</param>
/// <param name="Page">1-based page number (validated ≥ 1).</param>
/// <param name="PageSize">Page size (validated 1..100).</param>
public sealed record ReviewQueueQuery(ReviewQueueFilter Filter, int Page, int PageSize);

/// <summary>
/// A page of the queue. <see cref="Items"/> are ordered by source title (database collation), then recipe id,
/// so paging is stable.
/// </summary>
/// <param name="Items">The page's rows.</param>
/// <param name="Page">Echo of the requested page.</param>
/// <param name="PageSize">Echo of the requested page size.</param>
/// <param name="TotalCount">Recipes matching the whole filter.</param>
/// <param name="CountsByStatus">
/// Number of <b>non-Source translations</b> (recipe × language, any language, or only <see cref="ReviewQueueFilter.Lang"/>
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
/// <param name="TitleBg">The Bulgarian title (the source title on original catalogue recipes; a draft on English-source ones). Prefer <see cref="ReviewQueueItem.SourceTitle"/>.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Translations">Every translation that exists except the Source one (so Bg and Fi on an English-source recipe), ordered bg, en, fi.</param>
/// <param name="UpdatedAt">The recipe's <c>UpdatedAt</c> (UTC).</param>
public sealed record ReviewQueueItem(
    Guid RecipeId,
    string Slug,
    string TitleBg,
    Course? Course,
    string? Cuisine,
    ClassificationStatus Classification,
    IReadOnlyList<ReviewQueueTranslation> Translations,
    DateTime UpdatedAt)
{
    /// <summary>
    /// The language of the recipe's <see cref="TranslationStatus.Source"/> translation (Bg for the original catalogue,
    /// En for imported English recipes); null = unknown (the handler then assumes Bg, or a Source row in
    /// <see cref="Translations"/>).
    /// </summary>
    public Language? SourceLang { get; init; }

    /// <summary>The source translation's title; null = use <see cref="TitleBg"/>.</summary>
    public string? SourceTitle { get; init; }
}

/// <summary>The state of one non-source translation in the queue.</summary>
/// <param name="Lang">Language.</param>
/// <param name="Title">The translated title.</param>
/// <param name="Status">Review state.</param>
/// <param name="ReviewedAt">When it was approved (UTC), or null.</param>
public sealed record ReviewQueueTranslation(Language Lang, string Title, TranslationStatus Status, DateTime? ReviewedAt);
