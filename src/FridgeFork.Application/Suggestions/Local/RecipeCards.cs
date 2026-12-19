using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Comments;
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
    /// <paramref name="ratings"/> and the comment count from <paramref name="comments"/> (both in memory; none when null);
    /// the diets from the index. <paramref name="nutrition"/>: the <c>nutrition</c> feature is on for the caller, so the card
    /// carries the nutrition badge when the recipe's values may appear on cards (<see cref="RecipeCardDto.WithNutrition"/>).
    /// </summary>
    public static RecipeCardDto Plain(
        IndexedRecipe recipe,
        Language language,
        RecipeRatingCache? ratings = null,
        RecipeCommentCountCache? comments = null,
        bool nutrition = false) =>
        PlainCard(recipe, language, ratings, comments).WithNutrition(recipe, nutrition);

    private static RecipeCardDto PlainCard(
        IndexedRecipe recipe,
        Language language,
        RecipeRatingCache? ratings,
        RecipeCommentCountCache? comments)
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
            recipe.DietCodeList,
            comments?.Get(recipe.Id) ?? 0,
            MediaKeys.PublicPathOrNull(recipe.ImageKey),
            RatingMath.Average(rating),
            rating.Count);
    }

    /// <summary>
    /// The same plain card for the caller's own approved recipe read from the database (a Private recipe is never in the
    /// index). The title is in the served language (rule 7 for a User recipe: the requested language when shown, else
    /// the source, else the first shown); null when no translation is shown. No diets (they come from the index) and no
    /// comments (they are closed on a recipe that is not listed).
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
            [],
            0,
            MediaKeys.PublicPathOrNull(recipe.ImageKey));
    }

    /// <summary>
    /// What the given recipes need that the fridge lacks (the matching engine's rule: required products that are neither
    /// in <paramref name="fridge"/> nor pantry staples; optional ingredients never count), distinct, in recipe order and
    /// then ingredient order, named in <paramref name="language"/>. Recipes the index does not hold (no longer listed, or
    /// the caller's own private ones) add nothing.
    /// </summary>
    public static IReadOnlyList<MissingProductDto> MissingFor(
        IEnumerable<Guid> recipeIds,
        CatalogueData data,
        IReadOnlySet<Guid> fridge,
        Language language)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(fridge);
        var seen = new HashSet<Guid>();
        var missing = new List<MissingProductDto>();
        foreach (var recipeId in recipeIds)
        {
            if (!data.RecipesById.TryGetValue(recipeId, out var recipe))
            {
                continue;
            }

            foreach (var productId in recipe.Required)
            {
                if (fridge.Contains(productId)
                    || !data.Products.TryGetValue(productId, out var product)
                    || product.IsPantryStaple
                    || !seen.Add(productId))
                {
                    continue;
                }

                missing.Add(new MissingProductDto(product.Id, product.NameIn(language), product.Category));
            }
        }

        return missing;
    }
}
