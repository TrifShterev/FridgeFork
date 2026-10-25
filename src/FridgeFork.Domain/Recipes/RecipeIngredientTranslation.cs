using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Recipes;

/// <summary>
/// The free-text note of an ingredient line in one language ("за поръсване" / "for sprinkling").
/// Only lines that have a note get rows. Reviewed with the recipe's translation in that language.
/// </summary>
public class RecipeIngredientTranslation
{
    public Guid RecipeIngredientId { get; set; }

    public Language Lang { get; set; }

    public required string Note { get; set; }
}
