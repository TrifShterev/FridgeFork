using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>What a cookbook entry or meal-plan entry points at.</summary>
public enum KitchenItemKind
{
    Recipe,
    SavedMenu,
    KitchenMenu,
}

/// <summary>A named collection of recipes and menus.</summary>
public class Cookbook : Entity
{
    public Guid UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? HiddenAt { get; set; }

    public string? HiddenFromPlan { get; set; }

    public List<CookbookEntry> Entries { get; set; } = [];
}

/// <summary>Exactly one of the three targets is set, the one <see cref="Kind"/> names (check constraint).</summary>
public class CookbookEntry
{
    public Guid CookbookId { get; set; }

    public int Position { get; set; }

    public Guid UserId { get; set; }

    public KitchenItemKind Kind { get; set; }

    public Guid? RecipeId { get; set; }

    public Guid? SavedMenuId { get; set; }

    public Guid? KitchenMenuId { get; set; }
}
