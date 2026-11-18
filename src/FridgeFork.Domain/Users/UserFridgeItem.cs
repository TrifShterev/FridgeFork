using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>A product in a signed-in user's fridge. Guests keep theirs in the browser.</summary>
public class UserFridgeItem
{
    public Guid UserId { get; set; }

    public Guid ProductId { get; set; }

    public required Quantity Quantity { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>Optional best-before date, entered or confirmed by the user. Never supplied by the AI.</summary>
    public DateOnly? ExpiresOn { get; set; }

    /// <summary>How the item reached the fridge.</summary>
    public FridgeItemSource Source { get; set; }

    /// <summary>When the item was first added (UTC).</summary>
    public DateTime AddedAt { get; set; }
}

/// <summary>Where a fridge item came from.</summary>
public enum FridgeItemSource
{
    Manual = 0,
    Scan = 1,
    ShoppingList = 2,
    GuestMerge = 3,
}
