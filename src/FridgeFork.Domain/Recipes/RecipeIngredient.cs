using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Recipes;

/// <summary>One ingredient line of a recipe. A recipe may list the same product twice (dough and glaze).</summary>
public class RecipeIngredient : Entity
{
    public Guid RecipeId { get; set; }

    /// <summary>Display order, from 1.</summary>
    public int Position { get; set; }

    public Guid ProductId { get; set; }

    public required Quantity Quantity { get; set; }

    /// <summary>Shown as "Optional: …" and never penalised by matching.</summary>
    public bool IsOptional { get; set; }

    /// <summary>Notes such as "for sprinkling" or "grated", one row per language.</summary>
    public List<RecipeIngredientTranslation> Translations { get; set; } = [];
}
