using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>A saved, named set of products ("Save list" in the fridge panel).</summary>
public class ProductList : Entity
{
    public Guid UserId { get; set; }

    public required string Name { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<ProductListItem> Items { get; set; } = [];
}
