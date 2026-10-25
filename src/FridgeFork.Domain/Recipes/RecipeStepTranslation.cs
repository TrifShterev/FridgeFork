using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Recipes;

/// <summary>A step's text in one language. Reviewed with the recipe's translation in that language.</summary>
public class RecipeStepTranslation
{
    public Guid RecipeStepId { get; set; }

    public Language Lang { get; set; }

    public required string Text { get; set; }
}
