using FluentValidation;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Recipes.GetFeaturedRecipes;

/// <summary>Featured recipes input (<c>GET /api/v1/recipes/featured?count=</c>).</summary>
/// <param name="Count">How many recipes, 1..12; null means <see cref="DefaultCount"/>.</param>
public sealed record GetFeaturedRecipesQuery(int? Count)
{
    public const int DefaultCount = 3;
    public const int MaxCount = 12;
}

/// <summary>Rules for <see cref="GetFeaturedRecipesQuery"/>.</summary>
public sealed class GetFeaturedRecipesQueryValidator : AbstractValidator<GetFeaturedRecipesQuery>
{
    public GetFeaturedRecipesQueryValidator()
    {
        RuleFor(q => q.Count)
            .InclusiveBetween(1, GetFeaturedRecipesQuery.MaxCount)
            .When(q => q.Count is not null);
    }
}

/// <summary>A random handful of recipes with a photo, for the landing page.</summary>
/// <param name="Items">
/// Up to <c>count</c> distinct recipe cards in random order (fewer when the catalogue has fewer eligible recipes; empty
/// when it has none). Cards carry no fridge match (<c>coverage</c> 0) and always have an <c>imageUrl</c>.
/// </param>
public sealed record FeaturedRecipesResponse(IReadOnlyList<RecipeCardDto> Items);

/// <summary>
/// Use case: pick random featured recipes from the in-memory <see cref="CatalogueIndex"/> (rule 6, no database query).
/// The pool is <see cref="CatalogueData.WithPhotoIn"/>: listed recipes (public, not deleted or hidden, the same set
/// suggestions and search use) that have a photo and are shown in the requested language itself (rule 7, no fallback
/// to another language). A new uniform random sample on every call. Open to guests.
/// Throws <see cref="Common.CatalogueNotReadyException"/> before the index is loaded.
/// </summary>
public sealed class GetFeaturedRecipesHandler(
    CatalogueIndex index,
    Random? random = null,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null,
    NutritionAccess? nutrition = null)
{
    private readonly Random _random = random ?? Random.Shared;

    /// <summary>
    /// <see cref="Handle"/> with the nutrition badge when the <c>nutrition</c> feature is on for the caller
    /// (<see cref="NutritionAccess"/>).
    /// </summary>
    public async Task<FeaturedRecipesResponse> HandleAsync(GetFeaturedRecipesQuery query, Language language, CancellationToken cancellationToken) =>
        Handle(query, language, nutrition is not null && await nutrition.IsShownAsync(cancellationToken));

    /// <summary>The sample; cards carry the nutrition badge only when <paramref name="withNutrition"/>.</summary>
    public FeaturedRecipesResponse Handle(GetFeaturedRecipesQuery query, Language language, bool withNutrition = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pool = index.Current.WithPhotoIn(language);
        var count = Math.Min(query.Count ?? GetFeaturedRecipesQuery.DefaultCount, pool.Count);
        if (count <= 0)
        {
            return new FeaturedRecipesResponse([]);
        }

        // Partial Fisher–Yates over the indices: count distinct picks, each uniformly random, without copying the pool.
        var indices = new int[pool.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = i;
        }

        var items = new List<RecipeCardDto>(count);
        for (var i = 0; i < count; i++)
        {
            var j = _random.Next(i, indices.Length);
            (indices[i], indices[j]) = (indices[j], indices[i]);
            items.Add(RecipeCards.Plain(pool[indices[i]], language, ratings, comments, withNutrition));
        }

        return new FeaturedRecipesResponse(items);
    }
}
