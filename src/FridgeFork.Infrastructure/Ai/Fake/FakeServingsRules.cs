using FridgeFork.Application.Translation.Nutrition;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic rules for the fake servings verifier (tests and CI). In order: an explicit yield in the title or steps
/// (<see cref="ExplicitYieldParser"/>) gives that number as "explicit"/high; otherwise, with an energy hint, one serving per 500 kcal
/// (1 to 50) as "quantities"/low; otherwise a typical count by course (dessert 8, anything else 4) as "typical"/low. The current servings
/// value is not in the input, so the fake cannot see it either.
/// </summary>
public static class FakeServingsRules
{
    public static RecipeServingsResultPayload Verify(RecipeServingsItemPayload recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (ExplicitYieldParser.Find(recipe.Title, recipe.Steps) is { } explicitYield)
        {
            return new RecipeServingsResultPayload(recipe.Key, explicitYield.Servings, RecipeServingsVocabulary.Explicit, RecipeServingsVocabulary.High, "Fake rules: the text states the yield.");
        }

        if (recipe.TotalKcal is > 0)
        {
            var servings = Math.Clamp((int)Math.Round(recipe.TotalKcal.Value / 500d, MidpointRounding.AwayFromZero), RecipeServingsLimits.MinServings, RecipeServingsLimits.MaxServings);
            return new RecipeServingsResultPayload(recipe.Key, servings, RecipeServingsVocabulary.Quantities, RecipeServingsVocabulary.Low, "Fake rules: about 500 kcal per serving.");
        }

        var typical = string.Equals(recipe.Course, "Dessert", StringComparison.OrdinalIgnoreCase) ? 8 : 4;
        return new RecipeServingsResultPayload(recipe.Key, typical, RecipeServingsVocabulary.Typical, RecipeServingsVocabulary.Low, "Fake rules: a typical count for this course.");
    }
}
