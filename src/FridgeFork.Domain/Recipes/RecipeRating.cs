namespace FridgeFork.Domain.Recipes;

/// <summary>A user's star vote (1-5) on a recipe. One row per user and recipe (key: user + recipe).</summary>
public class RecipeRating
{
    public Guid UserId { get; set; }

    public Guid RecipeId { get; set; }

    /// <summary>1..5 (a check constraint enforces it).</summary>
    public byte Stars { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
