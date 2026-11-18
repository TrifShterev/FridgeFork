namespace FridgeFork.Domain.Users;

/// <summary>A recipe on a user's dashboard. Saving twice keeps one row (key: user + recipe).</summary>
public class SavedRecipe
{
    public Guid UserId { get; set; }

    public Guid RecipeId { get; set; }

    public DateTime SavedAt { get; set; }

    /// <summary>When a plan downgrade hid this save (UTC); null while it is visible.</summary>
    public DateTime? HiddenAt { get; set; }

    /// <summary>The plan (role name) the user had when this save was hidden; null while visible.</summary>
    public string? HiddenFromPlan { get; set; }
}
