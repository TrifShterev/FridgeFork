using FluentValidation;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes.Seo;

// The public SEO feeds (docs/seo-plan.md, Wave 1, items 3–4): the sitemap feed, the cuisine and course hubs, and their
// facets. Every one returns indexable recipes only (RecipeIndexing: listed and not from gotvach.bg) and is served from the
// in-memory CatalogueIndex (rule 6): no database query per request. Open to guests, behind the launch switch.

// ---------------------------------------------------------------- Sitemap feed

/// <summary>Sitemap feed input (<c>GET /api/v1/recipes/sitemap-feed?page=&amp;pageSize=</c>).</summary>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..5,000 (default 1,000; a sitemap file holds at most 5,000 URLs).</param>
public sealed record SitemapFeedQuery(int? Page, int? PageSize)
{
    public const int DefaultPageSize = 1_000;
    public const int MaxPageSize = 5_000;
    public const int MaxPage = 10_000;
}

/// <summary>Rules for <see cref="SitemapFeedQuery"/>.</summary>
public sealed class SitemapFeedQueryValidator : AbstractValidator<SitemapFeedQuery>
{
    public SitemapFeedQueryValidator()
    {
        RuleFor(q => q.Page).InclusiveBetween(1, SitemapFeedQuery.MaxPage).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, SitemapFeedQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>One indexable recipe in the sitemap feed.</summary>
/// <param name="Slug">The recipe slug (the page is <c>/{lang}/recipes/{slug}</c>).</param>
/// <param name="Languages">
/// The languages the recipe is shown in itself (bg, en, fi order; never empty): one URL per language, each listing the
/// others as <c>hreflang</c> alternates.
/// </param>
/// <param name="UpdatedAt">When the recipe or one of its texts last changed (UTC, the <c>lastmod</c>), or null when unknown.</param>
public sealed record SitemapFeedItemDto(string Slug, IReadOnlyList<Language> Languages, DateTimeOffset? UpdatedAt);

/// <summary>A page of the sitemap feed.</summary>
/// <param name="Items">The page's recipes, ordered by slug (ordinal), so pages are stable.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Every indexable recipe (pages = ceil(totalCount / pageSize)).</param>
public sealed record SitemapFeedResponse(IReadOnlyList<SitemapFeedItemDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Use case: the sitemap feed. Every indexable recipe (<see cref="IndexedRecipe.IsIndexable"/>: listed, not from
/// gotvach.bg; unlisted and deleted recipes are not in the index at all) shown in at least one language, ordered by slug,
/// paged. Language-independent. From <see cref="CatalogueData.SitemapRecipes"/>; throws
/// <see cref="Common.CatalogueNotReadyException"/> before the index is loaded.
/// </summary>
public sealed class GetSitemapFeedHandler(CatalogueIndex index)
{
    public SitemapFeedResponse Handle(SitemapFeedQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var recipes = index.Current.SitemapRecipes;
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? SitemapFeedQuery.DefaultPageSize;
        var items = recipes
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new SitemapFeedItemDto(r.Slug, r.Languages, r.UpdatedAt))
            .ToList();
        return new SitemapFeedResponse(items, page, pageSize, recipes.Count);
    }
}

// ---------------------------------------------------------------- Browse (hubs)

/// <summary>Hub input (<c>GET /api/v1/recipes/browse?cuisine=&amp;course=&amp;page=&amp;pageSize=</c>).</summary>
/// <param name="Cuisine">Lower-case cuisine code, or null for every cuisine.</param>
/// <param name="Course">Course, or null for every course.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 24).</param>
public sealed record BrowseRecipesQuery(string? Cuisine, Course? Course, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 100;
    public const int MaxPage = 10_000;
}

/// <summary>Rules for <see cref="BrowseRecipesQuery"/>.</summary>
public sealed class BrowseRecipesQueryValidator : AbstractValidator<BrowseRecipesQuery>
{
    public BrowseRecipesQueryValidator()
    {
        RuleFor(q => q.Cuisine!).CuisineCode().When(q => !string.IsNullOrWhiteSpace(q.Cuisine));
        RuleFor(q => q.Course).IsInEnum().When(q => q.Course is not null);
        RuleFor(q => q.Page).InclusiveBetween(1, BrowseRecipesQuery.MaxPage).When(q => q.Page is not null);
        RuleFor(q => q.PageSize).InclusiveBetween(1, BrowseRecipesQuery.MaxPageSize).When(q => q.PageSize is not null);
    }
}

/// <summary>A page of a recipe hub.</summary>
/// <param name="Items">The page's recipe cards in the request language (no fridge match: <c>coverage</c> 0).</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Indexable recipes in the hub (0: the hub does not exist, answer 404 at the edge).</param>
public sealed record BrowseRecipesResponse(IReadOnlyList<RecipeCardDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Use case: a cuisine or course hub page. Indexable recipes (listed, not from gotvach.bg) shown in the request language
/// itself, filtered by <c>cuisine</c> and/or <c>course</c> (both: recipes matching both), in browse order (photo first,
/// then title, then id; see <see cref="IndexableCatalogue"/>), paged. From the in-memory index; cards carry the rating
/// badge, diets and comment count from memory. Throws <see cref="Common.CatalogueNotReadyException"/> before the index is
/// loaded.
/// </summary>
public sealed class BrowseRecipesHandler(
    CatalogueIndex index,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null,
    NutritionAccess? nutrition = null)
{
    /// <summary>
    /// <see cref="Handle"/> with the nutrition badge when the <c>nutrition</c> feature is on <b>globally</b> (the response
    /// is cached publicly, so a company override does not apply here).
    /// </summary>
    public async Task<BrowseRecipesResponse> HandleAsync(BrowseRecipesQuery query, Language language, CancellationToken cancellationToken) =>
        Handle(query, language, nutrition is not null && await nutrition.IsShownToEveryoneAsync(cancellationToken));

    /// <summary>The hub page; cards carry the nutrition badge only when <paramref name="withNutrition"/>.</summary>
    public BrowseRecipesResponse Handle(BrowseRecipesQuery query, Language language, bool withNutrition = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        var catalogue = index.Current.IndexableIn(language);
        var cuisine = string.IsNullOrWhiteSpace(query.Cuisine) ? null : query.Cuisine.Trim().ToLowerInvariant();

        IReadOnlyList<IndexedRecipe> hub;
        if (cuisine is not null)
        {
            hub = catalogue.ByCuisine.TryGetValue(cuisine, out var byCuisine) ? byCuisine : [];
            if (query.Course is { } both)
            {
                hub = [.. hub.Where(r => r.Course == both)];
            }
        }
        else if (query.Course is { } course)
        {
            hub = catalogue.ByCourse.TryGetValue(course, out var byCourse) ? byCourse : [];
        }
        else
        {
            hub = catalogue.Recipes;
        }

        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? BrowseRecipesQuery.DefaultPageSize;
        var items = hub
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => RecipeCards.Plain(r, language, ratings, comments, withNutrition))
            .ToList();
        return new BrowseRecipesResponse(items, page, pageSize, hub.Count);
    }
}

// ---------------------------------------------------------------- Facets

/// <summary>Facets input (<c>GET /api/v1/recipes/facets?minCount=</c>).</summary>
/// <param name="MinCount">Leave out cuisines and courses with fewer indexable recipes than this (1..1,000, default 1).</param>
public sealed record RecipeFacetsQuery(int? MinCount)
{
    public const int MaxMinCount = 1_000;
}

/// <summary>Rules for <see cref="RecipeFacetsQuery"/>.</summary>
public sealed class RecipeFacetsQueryValidator : AbstractValidator<RecipeFacetsQuery>
{
    public RecipeFacetsQueryValidator()
    {
        RuleFor(q => q.MinCount).InclusiveBetween(1, RecipeFacetsQuery.MaxMinCount).When(q => q.MinCount is not null);
    }
}

/// <summary>A cuisine hub.</summary>
/// <param name="Cuisine">Lower-case cuisine code (the hub is <c>/{lang}/recipes/cuisine/{cuisine}</c>).</param>
/// <param name="Count">Indexable recipes in it, shown in the request language.</param>
public sealed record CuisineFacetDto(string Cuisine, int Count);

/// <summary>A course hub.</summary>
/// <param name="Course">The course (the hub is <c>/{lang}/recipes/course/{course}</c>).</param>
/// <param name="Count">Indexable recipes in it, shown in the request language.</param>
public sealed record CourseFacetDto(Course Course, int Count);

/// <summary>The hubs that exist in one language.</summary>
/// <param name="Language">The language the counts are for.</param>
/// <param name="TotalCount">Indexable recipes shown in that language.</param>
/// <param name="Cuisines">Cuisines with at least <c>minCount</c> recipes, most recipes first, then by code.</param>
/// <param name="Courses">Courses with at least <c>minCount</c> recipes, in course order (starter, main, dessert, ...).</param>
public sealed record RecipeFacetsResponse(
    Language Language,
    int TotalCount,
    IReadOnlyList<CuisineFacetDto> Cuisines,
    IReadOnlyList<CourseFacetDto> Courses);

/// <summary>
/// Use case: the cuisine and course hubs with their recipe counts, for the hub sitemap, the footer and the landing links.
/// Counts indexable recipes (listed, not from gotvach.bg) shown in the request language itself, from the in-memory index.
/// Throws <see cref="Common.CatalogueNotReadyException"/> before the index is loaded.
/// </summary>
public sealed class GetRecipeFacetsHandler(CatalogueIndex index)
{
    public RecipeFacetsResponse Handle(RecipeFacetsQuery query, Language language)
    {
        ArgumentNullException.ThrowIfNull(query);
        var catalogue = index.Current.IndexableIn(language);
        var minCount = query.MinCount ?? 1;
        var cuisines = catalogue.ByCuisine
            .Where(pair => pair.Value.Count >= minCount)
            .Select(pair => new CuisineFacetDto(pair.Key, pair.Value.Count))
            .OrderByDescending(f => f.Count)
            .ThenBy(f => f.Cuisine, StringComparer.Ordinal)
            .ToList();
        var courses = catalogue.ByCourse
            .Where(pair => pair.Value.Count >= minCount)
            .Select(pair => new CourseFacetDto(pair.Key, pair.Value.Count))
            .OrderBy(f => f.Course)
            .ToList();
        return new RecipeFacetsResponse(language, catalogue.Recipes.Count, cuisines, courses);
    }
}
