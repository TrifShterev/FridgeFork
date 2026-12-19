using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes.SearchCatalogue;

/// <summary>Catalogue search input (<c>GET /api/v1/recipes/search</c>, every signed-in user).</summary>
/// <param name="Q">
/// Free text, at most 100 characters: every word must appear in the recipe's title or in the name of one of its
/// products, in the served language. Accent- and case-insensitive. Null or blank: no text filter.
/// </param>
/// <param name="Course">Exact course, or null.</param>
/// <param name="Cuisine">Exact lower-case cuisine code, or null.</param>
/// <param name="MaxMinutes">Total cooking time upper bound in minutes (inclusive, 1..1440); recipes with unknown time are left out. Null: no limit.</param>
/// <param name="Diets">Diet codes every result must fit (see <c>DietCode</c>), or null/empty.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..50 (default 20).</param>
public sealed record CatalogueSearchRequest(
    string? Q,
    Course? Course,
    string? Cuisine,
    int? MaxMinutes,
    IReadOnlyList<string>? Diets,
    int? Page,
    int? PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MaxTextLength = 100;
    public const int MaxPage = 10_000;
}

/// <summary>Rules for <see cref="CatalogueSearchRequest"/>.</summary>
public sealed class CatalogueSearchRequestValidator : AbstractValidator<CatalogueSearchRequest>
{
    public CatalogueSearchRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(CatalogueSearchRequest.MaxTextLength).PlainTextLine();
        RuleFor(r => r.Course).IsInEnum().When(r => r.Course is not null);
        RuleFor(r => r.Cuisine!).CuisineCode().When(r => !string.IsNullOrWhiteSpace(r.Cuisine));
        RuleFor(r => r.MaxMinutes)
            .InclusiveBetween(CookingTimeRange.MinBound, CookingTimeRange.MaxBound)
            .When(r => r.MaxMinutes is not null);
        this.ApplyDietCodes(r => r.Diets, nameof(CatalogueSearchRequest.Diets));
        RuleFor(r => r.Page).InclusiveBetween(1, CatalogueSearchRequest.MaxPage).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, CatalogueSearchRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>A page of catalogue search results.</summary>
/// <param name="Items">The page's recipe cards (no fridge match: <c>coverage</c> 0, no used or missing products).</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Recipes matching the whole query.</param>
public sealed record CatalogueSearchResponse(IReadOnlyList<RecipeCardDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Use case: search the listed catalogue (rule 7: only recipes guests may see, in shown languages) in memory over
/// <see cref="CatalogueIndex"/> (rule 6, no database query). Every signed-in user (User and above): 401 for guests.
/// <para>
/// Order: recipes whose title contains every word first, then those that match through their ingredients; within each
/// group recipes with a photo (<see cref="IndexedRecipe.HasPhoto"/>) before those without, then by folded title, then
/// id (deterministic). Without <c>q</c>, photo first, then by folded title. The photo never lifts an ingredient-only
/// match above a title match.
/// </para>
/// </summary>
public sealed class SearchCatalogueHandler(
    CatalogueIndex index,
    ICurrentUser caller,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null,
    NutritionAccess? nutrition = null)
{
    /// <summary><see cref="Handle"/> with the nutrition badge when the <c>nutrition</c> feature is on for the caller.</summary>
    public async Task<CatalogueSearchResponse> HandleAsync(CatalogueSearchRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireLevel(RoleLevel.User);
        return Handle(request, language, nutrition is not null && await nutrition.IsShownAsync(cancellationToken));
    }

    /// <summary>The search; cards carry the nutrition badge only when <paramref name="withNutrition"/>.</summary>
    public CatalogueSearchResponse Handle(CatalogueSearchRequest request, Language language, bool withNutrition = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireLevel(RoleLevel.User);

        var data = index.Current;
        var text = data.RecipeTextIn(language);
        var words = TextFolding.Fold(request.Q).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var diets = DietCodes.ToFlags(request.Diets);
        var cookingTime = new CookingTimeRange(null, request.MaxMinutes);
        var cuisine = string.IsNullOrWhiteSpace(request.Cuisine) ? null : request.Cuisine.Trim().ToLowerInvariant();

        var hits = new List<(IndexedRecipe Recipe, bool InTitle, string Title)>();
        foreach (var recipe in data.Recipes)
        {
            if ((request.Course is { } course && recipe.Course != course)
                || (cuisine is not null && !string.Equals(recipe.Cuisine, cuisine, StringComparison.Ordinal))
                || !cookingTime.Includes(recipe.Minutes)
                || (recipe.Diets & diets) != diets
                || text.For(recipe.Id) is not { } searchText)
            {
                continue;
            }

            var inTitle = words.All(w => searchText.Title.Contains(w, StringComparison.Ordinal));
            if (inTitle || words.All(w => searchText.Title.Contains(w, StringComparison.Ordinal) || searchText.Ingredients.Contains(w, StringComparison.Ordinal)))
            {
                hits.Add((recipe, inTitle, searchText.Title));
            }
        }

        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? CatalogueSearchRequest.DefaultPageSize;
        var items = hits
            .OrderByDescending(h => h.InTitle)
            .ThenByDescending(h => h.Recipe.HasPhoto)
            .ThenBy(h => h.Title, StringComparer.Ordinal)
            .ThenBy(h => h.Recipe.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(h => RecipeCards.Plain(h.Recipe, language, ratings, comments, withNutrition))
            .ToList();

        return new CatalogueSearchResponse(items, page, pageSize, hits.Count);
    }
}
