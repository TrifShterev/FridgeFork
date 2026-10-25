using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

public class ProductListItem
{
    public Guid ProductListId { get; set; }

    public Guid ProductId { get; set; }

    public required Quantity Quantity { get; set; }
}
