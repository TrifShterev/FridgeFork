using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// The admin recipe list (<c>GET /admin/recipes</c>): every recipe in the database, whatever its origin, visibility
/// or translation statuses. Implemented by domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>. Read-only
/// (<c>AsNoTracking</c>), EF Core LINQ only: no SQL strings.
/// <para>
/// Performance: about 5,000 recipes × 3 translations. One <c>COUNT</c> plus one page query (with the page's
/// translations in a second round trip, as <see cref="IReviewQueueReader"/> does) must stay well under 100 ms on the
/// dev instance. Suggested index: <c>IX_Recipes_DeletedAt_UpdatedAt (DeletedAt, UpdatedAt DESC) INCLUDE (Origin,
/// Visibility, Course, Cuisine, Difficulty, ClassificationStatus, Minutes)</c>; the existing
/// <c>RecipeTranslations (Lang, RecipeId) INCLUDE (Status)</c> index serves the per-language status filters and
/// <c>RecipeIngredients (ProductId)</c> the product-name match.
/// </para>
/// </summary>
public interface IAdminRecipeSearch
{
    Task<AdminRecipeSearchPage> SearchAsync(AdminRecipeSearchQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// The list query. Every non-null filter narrows the result (AND).
/// </summary>
/// <param name="Text">
/// Free text (1..100 chars, already trimmed), or null. A recipe matches when the text is <i>contained</i> in its slug,
/// in its title in <b>any</b> language, or in the name (any language) of a product one of its ingredient lines uses.
/// Accent- and case-insensitive through the database collation (<c>Latin1_General_100_CI_AI</c>). Pass it as a
/// parameter with LIKE wildcards (<c>%</c>, <c>_</c>, <c>[</c>) escaped, e.g.
/// <c>EF.Functions.Like(t.Title, pattern, "\\")</c>; never concatenate it into SQL.
/// </param>
/// <param name="Origin">Exact <see cref="Recipe.Origin"/>.</param>
/// <param name="Visibility">Exact <see cref="Recipe.Visibility"/>.</param>
/// <param name="Course">Exact <see cref="Recipe.Course"/>.</param>
/// <param name="Cuisine">Exact lower-case cuisine code.</param>
/// <param name="Difficulty">Exact <see cref="Recipe.Difficulty"/>.</param>
/// <param name="Classification">Exact <see cref="Recipe.ClassificationStatus"/>.</param>
/// <param name="TranslationStates">
/// Per-language state filters (only the languages listed): <see cref="TranslationStateFilter.Missing"/> = the recipe
/// has no translation row in that language; any other value = it has one with that status.
/// </param>
/// <param name="Deleted">Soft-deleted recipes: excluded (default), included, or only them.</param>
/// <param name="DisplayLang">The language <see cref="AdminRecipeSort.TitleAsc"/>/<see cref="AdminRecipeSort.TitleDesc"/> sort by (falling back to the Bulgarian title when missing).</param>
/// <param name="Sort">Order; ties broken by recipe id so paging is stable.</param>
/// <param name="Page">1-based page (validated ≥ 1).</param>
/// <param name="PageSize">1..100.</param>
public sealed record AdminRecipeSearchQuery(
    string? Text,
    Origin? Origin,
    Visibility? Visibility,
    Course? Course,
    string? Cuisine,
    Difficulty? Difficulty,
    ClassificationStatus? Classification,
    IReadOnlyDictionary<Language, TranslationStateFilter> TranslationStates,
    DeletedFilter Deleted,
    Language DisplayLang,
    AdminRecipeSort Sort,
    int Page,
    int PageSize)
{
    /// <summary>
    /// Cooking time lower bound in minutes, <b>inclusive</b>, on <see cref="Recipe.Minutes"/> (total = prep + cook), or
    /// null. Validated to 1..1440, and ≤ <see cref="MaxMinutes"/> when both are set.
    /// <para>
    /// Semantics (the same as the in-memory <see cref="FridgeFork.Application.Common.CookingTimeRange"/>): when <b>either</b> bound is set,
    /// a recipe matches only if <c>Minutes &gt; 0</c> (0 = unknown time is excluded) and
    /// <c>(MinMinutes is null || Minutes &gt;= MinMinutes) &amp;&amp; (MaxMinutes is null || Minutes &lt;= MaxMinutes)</c>.
    /// With both null there is no time filter (Minutes = 0 included). EF Core LINQ, e.g.
    /// <c>recipes.Where(r =&gt; r.Minutes &gt; 0 &amp;&amp; r.Minutes &gt;= min)</c>; the suggested
    /// <c>IX_Recipes_DeletedAt_UpdatedAt</c> above already INCLUDEs <c>Minutes</c>, so no extra index is needed.
    /// </para>
    /// </summary>
    public int? MinMinutes { get; init; }

    /// <summary>
    /// Cooking time upper bound in minutes, <b>inclusive</b>, on <see cref="Recipe.Minutes"/>, or null (validated
    /// 1..1440, ≥ <see cref="MinMinutes"/> when both are set). See <see cref="MinMinutes"/> for the full semantics,
    /// including the exclusion of <c>Minutes = 0</c> when any bound is set.
    /// </summary>
    public int? MaxMinutes { get; init; }
}

/// <summary>The state of one language a recipe must be in.</summary>
public enum TranslationStateFilter
{
    Source = 0,
    Draft = 1,
    Reviewed = 2,
    Machine = 3,

    /// <summary>No translation row in that language.</summary>
    Missing = 4,
}

/// <summary>How the list treats soft-deleted recipes.</summary>
public enum DeletedFilter
{
    Exclude = 0,
    Include = 1,
    Only = 2,
}

/// <summary>List order.</summary>
public enum AdminRecipeSort
{
    /// <summary>Last changed first (default).</summary>
    UpdatedDesc = 0,
    UpdatedAsc = 1,

    /// <summary>By title in the display language (Bulgarian when that language is missing).</summary>
    TitleAsc = 2,
    TitleDesc = 3,
    CreatedDesc = 4,
    CreatedAsc = 5,
    MinutesAsc = 6,
    MinutesDesc = 7,
}

/// <summary>A page of the list.</summary>
/// <param name="Items">The page's recipes, in <see cref="AdminRecipeSearchQuery.Sort"/> order.</param>
/// <param name="TotalCount">Recipes matching the whole query.</param>
public sealed record AdminRecipeSearchPage(IReadOnlyList<AdminRecipeSummary> Items, int TotalCount);

/// <summary>One recipe in the list (plain values, no EF entities).</summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug">Slug.</param>
/// <param name="Origin">Origin.</param>
/// <param name="Visibility">Visibility.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Cuisine">Cuisine code, or null.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="Classification">Where course and cuisine came from.</param>
/// <param name="Minutes">Total time.</param>
/// <param name="BaseServings">Servings.</param>
/// <param name="IngredientCount">Ingredient lines.</param>
/// <param name="StepCount">Steps.</param>
/// <param name="HasImage">True when <see cref="Recipe.ImageKey"/> is set.</param>
/// <param name="Translations">Every translation row (bg, en, fi as present), any order.</param>
/// <param name="CreatedAt">UTC.</param>
/// <param name="UpdatedAt">UTC.</param>
/// <param name="DeletedAt">UTC, or null.</param>
public sealed record AdminRecipeSummary(
    Guid Id,
    string Slug,
    Origin Origin,
    Visibility Visibility,
    Course? Course,
    string? Cuisine,
    Difficulty? Difficulty,
    ClassificationStatus Classification,
    int Minutes,
    int BaseServings,
    int IngredientCount,
    int StepCount,
    bool HasImage,
    IReadOnlyList<AdminRecipeSummaryText> Translations,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DeletedAt);

/// <summary>A recipe's title in one language with that translation's status.</summary>
public sealed record AdminRecipeSummaryText(Language Lang, string Title, TranslationStatus Status);
