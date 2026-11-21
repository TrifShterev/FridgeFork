using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>
/// One of a signed-in user's fridges. Every user has exactly one <b>main</b> fridge (<see cref="IsMain"/>, no name, created
/// lazily) and, on a paid plan, named extra fridges. At most one fridge is <see cref="IsActive"/>; the app reads and writes
/// the active fridge's items. A plan downgrade hides the extra fridges (<see cref="HiddenAt"/>) instead of deleting them.
/// </summary>
public class Fridge : Entity
{
    public const int NameMaxLength = 40;

    public Guid UserId { get; set; }

    /// <summary>The name of an extra fridge; null for the main fridge.</summary>
    public string? Name { get; set; }

    public bool IsMain { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? HiddenAt { get; set; }

    public string? HiddenFromPlan { get; set; }

    public List<UserFridgeItem> Items { get; set; } = [];
}
