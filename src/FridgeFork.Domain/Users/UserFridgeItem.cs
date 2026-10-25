using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>A product in a signed-in user's fridge. Guests keep theirs in the browser.</summary>
public class UserFridgeItem
{
    public Guid UserId { get; set; }

    public Guid ProductId { get; set; }

    public required Quantity Quantity { get; set; }

    public DateTime UpdatedAt { get; set; }
}
