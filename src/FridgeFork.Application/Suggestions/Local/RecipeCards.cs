using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>Recipe cards built from the <see cref="CatalogueIndex"/>, for lists that are not matched against a fridge.</summary>
public static class RecipeCards
{
    /// <summary>
    /// A card without a fridge match (catalogue search, the dashboard): title in the served language (rule 7: the
    /// requested one when shown, else a shown fallback), <c>coverage</c> 0, <c>matchedCount</c> 0, no used or
    /// missing products. <c>requiredCount</c> is the recipe's distinct required products.
    /// </summary>
    public static RecipeCardDto Plain(IndexedRecipe recipe, Language language)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var served = recipe.ServedLanguage(language);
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
            MediaKeys.PublicPathOrNull(recipe.ImageKey));
    }
}
