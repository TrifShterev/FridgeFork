using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Nutrition;

/// <summary>The weight of one countable unit (piece, clove, can, ...) of a product.</summary>
public class ProductUnitWeight
{
    public Guid ProductId { get; set; }

    public Unit Unit { get; set; }

    public decimal GramsPerUnit { get; set; }

    public UnitWeightSource Source { get; set; }

    public Guid? FoodPortionId { get; set; }

    public UnitWeightStatus Status { get; set; }
}
