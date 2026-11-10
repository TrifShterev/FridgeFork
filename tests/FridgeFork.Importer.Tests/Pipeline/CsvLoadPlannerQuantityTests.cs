using FridgeFork.Domain.Common;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Pipeline;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>From a structured row to the domain quantity: valid combinations are kept, invalid ones become Unspecified.</summary>
public sealed class CsvLoadPlannerQuantityTests
{
    private static StructuredRowRecord Row(decimal? amount, string unit, decimal? amountMax = null) =>
        new("salt", amount, amountMax, unit, Optional: false, Note: null, Skip: false);

    [Fact]
    public void ToTaste_AndUnspecified_KeepTheirSpecialQuantities()
    {
        CsvLoadPlanner.ToQuantity(Row(null, nameof(Unit.ToTaste))).ShouldBe(Quantity.ToTaste);
        CsvLoadPlanner.ToQuantity(Row(null, nameof(Unit.Unspecified))).ShouldBe(Quantity.Unspecified);
    }

    [Theory]
    [InlineData("Cup", 2)]                 // a unit outside the structuring vocabulary
    [InlineData("tablespoon", 2)]          // case-sensitive
    [InlineData("Gram", 0)]                // zero is not a measure
    [InlineData("Gram", -5)]               // negative
    [InlineData("Gram", 10_000_000)]       // above the largest amount
    [InlineData("Gram", 0.0004)]           // rounds to zero at three decimals
    public void AnInvalidCombination_BecomesUnspecified(string unit, double amount)
    {
        CsvLoadPlanner.ToQuantity(Row((decimal)amount, unit)).ShouldBe(Quantity.Unspecified);
    }

    [Theory]
    [InlineData(2, null, 2, null)]
    [InlineData(2, 3, 2, 3)]               // a real range
    [InlineData(2, 2, 2, null)]            // a top equal to the amount is no range
    [InlineData(2, 1, 2, null)]            // a top below the amount is no range
    public void AValidAmount_KeepsItsRange(int amount, int? amountMax, int expectedAmount, int? expectedMax)
    {
        var quantity = CsvLoadPlanner.ToQuantity(Row(amount, nameof(Unit.Gram), amountMax));

        quantity.ShouldBe(new Quantity(expectedAmount, expectedMax, Unit.Gram));
    }

    [Fact]
    public void AnAmountWithMoreDecimals_IsRoundedToThreeDecimals_AwayFromZero()
    {
        CsvLoadPlanner.ToQuantity(Row(1.23456m, nameof(Unit.Gram))).ShouldBe(new Quantity(1.235m, null, Unit.Gram));
    }
}
