using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Domain.Users;

/// <summary>A menu the user built and named: an ordered list of recipes, each with a course.</summary>
public class KitchenMenu : Entity
{
    public Guid UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>When a plan downgrade hid this menu (UTC); null while it is visible.</summary>
    public DateTime? HiddenAt { get; set; }

    /// <summary>The plan (role name) the user had when this menu was hidden; null while visible.</summary>
    public string? HiddenFromPlan { get; set; }

    public List<KitchenMenuItem> Items { get; set; } = [];
}

public class KitchenMenuItem
{
    public Guid KitchenMenuId { get; set; }

    public int Position { get; set; }

    public Guid RecipeId { get; set; }

    public Course Course { get; set; }
}
