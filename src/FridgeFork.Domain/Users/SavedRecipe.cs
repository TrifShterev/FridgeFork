namespace FridgeFork.Domain.Users;

/// <summary>A recipe on a user's dashboard. Saving twice keeps one row (key: user + recipe).</summary>
public class SavedRecipe
{
    public Guid UserId { get; set; }

    public Guid RecipeId { get; set; }

    public DateTime SavedAt { get; set; }
}
