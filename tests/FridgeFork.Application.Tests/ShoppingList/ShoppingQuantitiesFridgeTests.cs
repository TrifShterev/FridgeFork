using FridgeFork.Application.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// The fridge comparisons of the quantity-aware "add missing" rule (<see cref="ShoppingQuantities.Covers"/>,
/// <see cref="ShoppingQuantities.Subtract"/>, <see cref="ShoppingQuantities.AreComparable"/>): pure, no I/O. Grams with
/// kilograms and millilitres with litres convert; every other unit only compares with itself. Ranges compare on their
/// lower bound for the fridge and their upper bound for the need.
/// </summary>
public sealed class ShoppingQuantitiesFridgeTests
{
    // ---------------------------------------------------------------- AreComparable

    [Theory]
    [InlineData(Unit.Gram, Unit.Kilogram, true)]
    [InlineData(Unit.Millilitre, Unit.Litre, true)]
    [InlineData(Unit.Piece, Unit.Piece, true)]
    [InlineData(Unit.Tablespoon, Unit.Tablespoon, true)]
    [InlineData(Unit.Piece, Unit.Gram, false)]
    [InlineData(Unit.Tablespoon, Unit.Teaspoon, false)]
    [InlineData(Unit.Gram, Unit.Millilitre, false)]
    public void AreComparable_OnlyWithinOneFamily(Unit a, Unit b, bool expected)
    {
        ShoppingQuantities.AreComparable(Quantity.Of(1, a), Quantity.Of(1, b)).ShouldBe(expected);
        ShoppingQuantities.AreComparable(Quantity.Of(1, b), Quantity.Of(1, a)).ShouldBe(expected);
    }

    [Fact]
    public void AreComparable_NeedsAnAmountOnBothSides()
    {
        ShoppingQuantities.AreComparable(Quantity.ToTaste, Quantity.Of(1, Unit.Gram)).ShouldBeFalse();
        ShoppingQuantities.AreComparable(Quantity.Unspecified, Quantity.Of(1, Unit.Gram)).ShouldBeFalse();
        ShoppingQuantities.AreComparable(null, Quantity.Of(1, Unit.Gram)).ShouldBeFalse();
    }

    [Fact]
    public void HasAmount_IsFalseForToTasteAndUnspecified_EvenWithAUnit()
    {
        ShoppingQuantities.HasAmount(Quantity.ToTaste).ShouldBeFalse();
        ShoppingQuantities.HasAmount(Quantity.Unspecified).ShouldBeFalse();
        ShoppingQuantities.HasAmount(null).ShouldBeFalse();
        ShoppingQuantities.HasAmount(Quantity.Of(0, Unit.Gram)).ShouldBeTrue();
        ShoppingQuantities.HasAmount(Quantity.Range(2, 3, Unit.Piece)).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- Covers

    public static TheoryData<Quantity, Quantity, bool> CoverCases() => new()
    {
        // have, need, covers?
        { Quantity.Of(3, Unit.Piece), Quantity.Of(3, Unit.Piece), true },
        { Quantity.Of(1, Unit.Piece), Quantity.Of(3, Unit.Piece), false },
        { Quantity.Of(500, Unit.Gram), Quantity.Of(1, Unit.Kilogram), false },
        { Quantity.Of(1, Unit.Kilogram), Quantity.Of(500, Unit.Gram), true },
        { Quantity.Of(1.5m, Unit.Kilogram), Quantity.Of(500, Unit.Gram), true },
        { Quantity.Of(1, Unit.Litre), Quantity.Of(250, Unit.Millilitre), true },
        { Quantity.Of(250, Unit.Millilitre), Quantity.Of(1, Unit.Litre), false },
        // Ranges: the fridge counts its lower bound, the need its upper bound.
        { Quantity.Range(2, 3, Unit.Piece), Quantity.Of(3, Unit.Piece), false },
        { Quantity.Of(2, Unit.Piece), Quantity.Range(2, 3, Unit.Piece), false },
        { Quantity.Of(3, Unit.Piece), Quantity.Range(2, 3, Unit.Piece), true },
        // Different families never cover.
        { Quantity.Of(2, Unit.Tablespoon), Quantity.Of(100, Unit.Millilitre), false },
    };

    [Theory]
    [MemberData(nameof(CoverCases))]
    public void Covers_ComparesTheUpperBoundOfTheNeedWithTheLowerBoundOfTheFridge(Quantity have, Quantity need, bool expected) =>
        ShoppingQuantities.Covers(have, need).ShouldBe(expected);

    [Fact]
    public void Covers_IsFalseWhenNotComparable_NotAnException()
    {
        ShoppingQuantities.Covers(Quantity.Unspecified, Quantity.Of(1, Unit.Gram)).ShouldBeFalse();
        ShoppingQuantities.Covers(Quantity.Of(1, Unit.Gram), Quantity.ToTaste).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- Subtract

    public static TheoryData<Quantity, Quantity, Quantity?> SubtractCases() => new()
    {
        // need, have, what is left to buy (null when not comparable)
        { Quantity.Of(3, Unit.Piece), Quantity.Of(1, Unit.Piece), Quantity.Of(2, Unit.Piece) },
        { Quantity.Of(1.5m, Unit.Kilogram), Quantity.Of(500, Unit.Gram), Quantity.Of(1, Unit.Kilogram) },
        { Quantity.Of(2, Unit.Kilogram), Quantity.Of(500, Unit.Gram), Quantity.Of(1.5m, Unit.Kilogram) },
        { Quantity.Of(500, Unit.Gram), Quantity.Of(1, Unit.Kilogram), Quantity.Of(0, Unit.Gram) },
        { Quantity.Of(1, Unit.Litre), Quantity.Of(250, Unit.Millilitre), Quantity.Of(750, Unit.Millilitre) },
        { Quantity.Of(1.2m, Unit.Litre), Quantity.Of(500, Unit.Millilitre), Quantity.Of(700, Unit.Millilitre) },
        // Ranges: each bound minus the fridge amount, clamped at 0.
        { Quantity.Range(2, 3, Unit.Piece), Quantity.Of(1, Unit.Piece), Quantity.Range(1, 2, Unit.Piece) },
        { Quantity.Range(2, 3, Unit.Tablespoon), Quantity.Range(1, 2, Unit.Tablespoon), Quantity.Range(1, 2, Unit.Tablespoon) },
        { Quantity.Of(2, Unit.Piece), Quantity.Of(5, Unit.Piece), Quantity.Of(0, Unit.Piece) },
        // Not comparable: no result.
        { Quantity.Of(100, Unit.Millilitre), Quantity.Of(1, Unit.Tablespoon), null },
    };

    [Theory]
    [MemberData(nameof(SubtractCases))]
    public void Subtract_IsTheNeedMinusTheFridge_ClampedAtZero_InTheDisplayUnit(Quantity need, Quantity have, Quantity? expected) =>
        ShoppingQuantities.Subtract(need, have).ShouldBe(expected);

    [Fact]
    public void Subtract_ReadsARangeFridgeByItsLowerBound()
    {
        // 3 pieces needed, the fridge says "2 to 3": 1 left to buy at least (the fridge may hold only 2).
        ShoppingQuantities.Subtract(Quantity.Of(3, Unit.Piece), Quantity.Range(2, 3, Unit.Piece))
            .ShouldBe(Quantity.Of(1, Unit.Piece));
    }

    [Fact]
    public void Subtract_ReadsAKilogramFridgeForAGramNeed()
    {
        ShoppingQuantities.Subtract(Quantity.Of(800, Unit.Gram), Quantity.Of(0.5m, Unit.Kilogram))
            .ShouldBe(Quantity.Of(300, Unit.Gram));
    }

    [Fact]
    public void Subtract_ThrowsForNullArguments()
    {
        Should.Throw<ArgumentNullException>(() => ShoppingQuantities.Subtract(null!, Quantity.Of(1, Unit.Gram)));
        Should.Throw<ArgumentNullException>(() => ShoppingQuantities.Subtract(Quantity.Of(1, Unit.Gram), null!));
    }
}
