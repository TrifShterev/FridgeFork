using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Recipes;

/// <summary>One numbered step of the method. Its text lives in <see cref="Translations"/>.</summary>
public class RecipeStep : Entity
{
    public Guid RecipeId { get; set; }

    /// <summary>Step number, from 1.</summary>
    public int Order { get; set; }

    public List<RecipeStepTranslation> Translations { get; set; } = [];
}
