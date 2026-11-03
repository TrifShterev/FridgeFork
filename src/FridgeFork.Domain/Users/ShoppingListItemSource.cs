using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>
/// A recipe ingredient line a <see cref="ShoppingListItem"/> is on the list for. The key is the item's key plus the
/// recipe and the line's position, because a recipe may list the same product twice (dough and glaze). The quantity is
/// copied when the line is added, at the recipe's base servings, and is never refreshed. Deleting the recipe removes
/// its lines (the importer's e2e reset hard-deletes recipes).
/// </summary>
public class ShoppingListItemSource
{
    public Guid UserId { get; set; }

    public Guid ProductId { get; set; }

    public Guid RecipeId { get; set; }

    /// <summary><c>RecipeIngredient.Position</c> of the line (from 1).</summary>
    public int Position { get; set; }

    public required Quantity Quantity { get; set; }
}
