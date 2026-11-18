namespace FridgeFork.Domain.Users;

/// <summary>
/// A generated menu a user saved. There is no Menu table: a saved menu stores its three recipe ids.
/// <see cref="MenuId"/> is the deterministic key the API derives from those ids, so saving is an idempotent PUT.
/// </summary>
public class SavedMenu
{
    public Guid UserId { get; set; }

    public Guid MenuId { get; set; }

    public Guid StarterId { get; set; }

    public Guid MainId { get; set; }

    public Guid DessertId { get; set; }

    /// <summary>The menu's theme, e.g. the cuisine code it was named after ("italian").</summary>
    public string? Theme { get; set; }

    /// <summary>The user's own name for the menu; null falls back to the theme title.</summary>
    public string? Name { get; set; }

    public DateTime SavedAt { get; set; }

    /// <summary>When a plan downgrade hid this save (UTC); null while it is visible.</summary>
    public DateTime? HiddenAt { get; set; }

    /// <summary>The plan (role name) the user had when this save was hidden; null while visible.</summary>
    public string? HiddenFromPlan { get; set; }
}
