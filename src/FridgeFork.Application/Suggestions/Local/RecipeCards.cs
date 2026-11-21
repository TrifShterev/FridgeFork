using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>Recipe cards built from the <see cref="CatalogueIndex"/>, for lists that are not matched against a fridge.</summary>
public static class RecipeCards
{
    /// <summary>
    /// A card without a fridge match (catalogue search, the dashboard): title in the served language (rule 7: the
    /// requested one when shown, else a shown fallback), <c>coverage</c> 0, <c>matchedCount</c> 0, no used or
    /// missing products. <c>requiredCount</c> is the recipe's distinct required products. The rating badge comes from
    /// <paramref name="ratings"/> (in memory; none when null).
    /// </summary>
    public static RecipeCardDto Plain(IndexedRecipe recipe, Language language, RecipeRatingCache? ratings = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var served = recipe.ServedLanguage(language);
        var rating = ratings?.Get(recipe.Id) ?? RatingTotals.None;
        return new RecipeCardDto(
            recipe.Id,
            recipe.Slug,
            recipe.TitleIn(served),
            served,
            recipe.Origin,
            recipe.Course,
            recipe.Cuisine,
            recipe.Minutes,
            recipe.Difficulty,
            0,
            recipe.Required.Count,
            0,
            [],
            [],
            MediaKeys.PublicPathOrNull(recipe.ImageKey),
            RatingMath.Average(rating),
            rating.Count);
    }

    /// <summary>
    /// The same plain card for the caller's own approved recipe read from the database (a Private recipe is never in the
    /// index). The title is in the served language (rule 7 for a User recipe: the requested language when shown, else
    /// the source, else the first shown); null when no translation is shown.
    /// </summary>
    public static RecipeCardDto? Own(OwnRecipeCard recipe, Language language)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var statuses = recipe.Titles
            .GroupBy(t => t.Lang)
            .ToDictionary(g => g.Key, g => g.First().Status);
        if (RecipeVisibility.ServedLanguage(Origin.User, statuses, language) is not { } served)
        {
            return null;
        }

        return new RecipeCardDto(
            recipe.Id,
            recipe.Slug,
            recipe.Titles.First(t => t.Lang == served).Title,
            served,
            Origin.User,
            recipe.Course,
            string.IsNullOrWhiteSpace(recipe.Cuisine) ? null : recipe.Cuisine.Trim().ToLowerInvariant(),
            recipe.Minutes,
            recipe.Difficulty,
            0,
            recipe.RequiredCount,
            0,
            [],
            [],
            MediaKeys.PublicPathOrNull(recipe.ImageKey));
    }
}
