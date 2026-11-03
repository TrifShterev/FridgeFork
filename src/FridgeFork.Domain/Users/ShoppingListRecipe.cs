namespace FridgeFork.Domain.Users;

/// <summary>
/// A recipe on a user's shopping list and the number of servings the user wants of it. The quantities of its
/// <see cref="ShoppingListItemSource"/> lines stay at the recipe's base servings; the application scales them by
/// <see cref="Servings"/> / <c>Recipe.BaseServings</c>. A row exists while at least one source line of that user
/// references the recipe, and is removed with the last one.
/// </summary>
public class ShoppingListRecipe
{
    public Guid UserId { get; set; }

    public Guid RecipeId { get; set; }

    /// <summary>The servings the user wants (the recipe's base servings until changed).</summary>
    public int Servings { get; set; }

    /// <summary>When the row was created or its servings last changed (UTC).</summary>
    public DateTime UpdatedAt { get; set; }
}
