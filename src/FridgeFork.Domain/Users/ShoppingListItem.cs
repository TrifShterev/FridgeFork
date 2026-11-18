using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>
/// One product on a signed-in user's shopping list. A user has one combined list with one item per product, so the
/// key is (<see cref="UserId"/>, <see cref="ProductId"/>). The recipe ingredient lines the product was added for are
/// its <see cref="Sources"/>; an item that was only added by hand has none.
/// </summary>
public class ShoppingListItem
{
    public Guid UserId { get; set; }

    public Guid ProductId { get; set; }

    /// <summary>True once the user added the product by hand (it never goes back to false).</summary>
    public bool IsManual { get; set; }

    /// <summary>Ticked off as bought. Adding something new for the product un-checks it again.</summary>
    public bool IsChecked { get; set; }

    /// <summary>When the product first came onto the list (UTC).</summary>
    public DateTime AddedAt { get; set; }

    /// <summary>When the item last changed: checked, un-checked, or given a new source (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// What the user had of the product in the fridge when "add missing" first put it on the list as partly covered
    /// (a single amount, never a range); subtracted from the total on read. Null = nothing subtracted.
    /// </summary>
    public Quantity? FridgeQuantity { get; set; }

    /// <summary>The recipe lines the product is on the list for, with their quantities as copied when added.</summary>
    public List<ShoppingListItemSource> Sources { get; set; } = [];
}
