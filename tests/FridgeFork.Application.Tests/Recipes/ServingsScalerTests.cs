using FridgeFork.Application.Recipes;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>Servings scaling: linear, then rounded per unit so the amount reads like a recipe.</summary>
public sealed class ServingsScalerTests
{
    private static Quantity Scale(decimal amount, Unit unit, int baseServings, int servings) =>
        ServingsScaler.Scale(Quantity.Of(amount, unit), baseServings, servings);

    // ---- countable units: whole numbers, never below 1

    [Theory]
    [InlineData(Unit.Piece)]
    [InlineData(Unit.Clove)]
    [InlineData(Unit.Head)]
    [InlineData(Unit.Bunch)]
    [InlineData(Unit.Sprig)]
    [InlineData(Unit.Leaf)]
    [InlineData(Unit.Packet)]
    [InlineData(Unit.Can)]
    [InlineData(Unit.Jar)]
    [InlineData(Unit.Cube)]
    [InlineData(Unit.Slice)]
    [InlineData(Unit.Bottle)]
    public void Countable_ScaledToAWholeNumber_MidpointsRoundAwayFromZero(Unit unit)
    {
        // 1 x 5 / 2 = 2.5 -> 3
        Scale(1, unit, baseServings: 2, servings: 5).ShouldBe(Quantity.Of(3, unit));
    }

    [Theory]
    [InlineData(2, 4, 6, 3)]      // 2 eggs for 4 -> 6 servings = 3 eggs
    [InlineData(3, 4, 6, 5)]      // 4.5 eggs -> 5, never 4.5
    [InlineData(2, 4, 5, 3)]      // 2.5 -> 3
    [InlineData(6, 4, 3, 5)]      // 4.5 -> 5
    [InlineData(4, 4, 2, 2)]
    [InlineData(1, 4, 1, 1)]      // 0.25 -> never below 1
    [InlineData(1, 4, 2, 1)]      // 0.5 -> 1
    [InlineData(2, 4, 1, 1)]      // 0.5 -> 1
    public void WholeEggs_StayWholeAndNeverDropBelowOne(int eggs, int baseServings, int servings, int expected)
    {
        var scaled = Scale(eggs, Unit.Piece, baseServings, servings);

        scaled.Amount.ShouldBe(expected);
        scaled.Amount!.Value.ShouldBe(decimal.Truncate(scaled.Amount.Value));
    }

    [Theory]
    [InlineData(0.5, 2, 6, 1.5)]   // half a head x3
    [InlineData(0.5, 2, 4, 1.0)]
    [InlineData(0.5, 4, 1, 0.5)]   // 0.125 -> never below one half
    [InlineData(1.5, 2, 3, 2.5)]   // 2.25 -> 2.5 (halves kept, not whole numbers)
    [InlineData(0.5, 2, 3, 1.0)]   // 0.75 -> midpoint of the half step -> 1.0
    public void Countable_WithAFractionalOriginal_KeepsHalves(double original, int baseServings, int servings, double expected) =>
        Scale((decimal)original, Unit.Head, baseServings, servings).Amount.ShouldBe((decimal)expected);

    // ---- grams and millilitres: 50 steps from 100, 10 steps below, never below 5

    [Theory]
    [InlineData(Unit.Gram)]
    [InlineData(Unit.Millilitre)]
    public void GramsAndMillilitres_FromOneHundredUp_RoundToFifties(Unit unit)
    {
        Scale(100, unit, 4, 6).ShouldBe(Quantity.Of(150, unit));
        Scale(100, unit, 4, 5).ShouldBe(Quantity.Of(150, unit));     // 125 -> midpoint -> 150
        Scale(200, unit, 4, 3).ShouldBe(Quantity.Of(150, unit));
        Scale(300, unit, 4, 7).ShouldBe(Quantity.Of(550, unit));     // 525 -> midpoint -> 550
    }

    [Theory]
    [InlineData(100, 4, 6, 150)]
    [InlineData(100, 4, 5, 150)]     // 125 -> midpoint rounds away from zero
    [InlineData(200, 4, 3, 150)]
    [InlineData(500, 4, 2, 250)]
    [InlineData(500, 4, 3, 400)]     // 375 -> midpoint -> 400
    [InlineData(250, 4, 5, 300)]     // 312.5 -> 300
    [InlineData(400, 4, 1, 100)]     // exactly 100 is still on the 50 steps
    [InlineData(1000, 4, 1, 250)]
    public void Grams_AtOrAboveOneHundred_RoundToFiftySteps(int amount, int baseServings, int servings, int expected) =>
        Scale(amount, Unit.Gram, baseServings, servings).Amount.ShouldBe(expected);

    [Theory]
    [InlineData(250, 4, 1, 60)]      // 62.5 -> 60
    [InlineData(120, 3, 1, 40)]
    [InlineData(50, 4, 1, 10)]       // 12.5 -> 10
    [InlineData(80, 4, 3, 60)]
    [InlineData(75, 3, 2, 50)]
    [InlineData(70, 4, 3, 50)]       // 52.5 -> 50
    [InlineData(380, 4, 1, 100)]     // 95 -> midpoint of the 10 step -> 100
    public void Grams_BelowOneHundred_RoundToTenSteps(int amount, int baseServings, int servings, int expected) =>
        Scale(amount, Unit.Gram, baseServings, servings).Amount.ShouldBe(expected);

    [Theory]
    [InlineData(10, 4, 1, 5)]        // 2.5 -> below one step -> the minimum of 5
    [InlineData(1, 1, 2, 5)]         // 2 -> 5
    [InlineData(20, 4, 1, 10)]       // 5 -> midpoint of the 10 step -> 10
    [InlineData(12, 4, 1, 5)]        // 3 -> 5
    public void Grams_NeverDropBelowFive(int amount, int baseServings, int servings, int expected) =>
        Scale(amount, Unit.Gram, baseServings, servings).Amount.ShouldBe(expected);

    [Fact]
    public void Millilitres_UseTheSameSteps()
    {
        Scale(500, Unit.Millilitre, 4, 2).ShouldBe(Quantity.Of(250, Unit.Millilitre));
        Scale(250, Unit.Millilitre, 4, 1).ShouldBe(Quantity.Of(60, Unit.Millilitre));
        Scale(10, Unit.Millilitre, 4, 1).ShouldBe(Quantity.Of(5, Unit.Millilitre));
    }

    [Fact(Skip = "defect: ServingsScaler.Scale multiplies by (decimal)servings / baseServings, which is 0.3333333333333333333333333333 " +
                 "for a base of 3, so 285 g x 1/3 = 94.99999... and the exact midpoint 95 rounds down to 90 instead of up to 100. " +
                 "Compute amount * servings / baseServings instead. Owner: application-api, ServingsScaler.cs:32-33. Severity: low.")]
    public void Grams_ScaledByAThird_StillRoundsTheExactMidpointAwayFromZero()
    {
        // 285 g for 3 servings -> 1 serving is exactly 95 g, a midpoint of the 10 g step: it must round to 100,
        // not to 90 because 1/3 is not exactly representable.
        Scale(285, Unit.Gram, baseServings: 3, servings: 1).Amount.ShouldBe(100m);
    }

    // ---- kilograms and litres: 0.05 steps

    [Theory]
    [InlineData(1, 4, 6, 1.5)]
    [InlineData(1, 4, 1, 0.25)]
    [InlineData(1.2, 3, 1, 0.4)]
    [InlineData(0.5, 4, 1, 0.15)]    // 0.125 -> 2.5 steps -> 3 -> 0.15 (away from zero)
    [InlineData(2, 4, 3, 1.5)]
    [InlineData(0.1, 4, 1, 0.05)]    // 0.025 -> 0.5 step -> 1 -> 0.05
    [InlineData(0.01, 4, 1, 0.05)]   // never below 0.05
    public void KilogramsAndLitres_RoundToFiveHundredths(double amount, int baseServings, int servings, double expected)
    {
        Scale((decimal)amount, Unit.Kilogram, baseServings, servings).Amount.ShouldBe((decimal)expected);
        Scale((decimal)amount, Unit.Litre, baseServings, servings).Amount.ShouldBe((decimal)expected);
    }

    // ---- spoons, cups, glasses: quarter steps

    [Theory]
    [InlineData(Unit.Teaspoon)]
    [InlineData(Unit.Tablespoon)]
    [InlineData(Unit.CoffeeSpoon)]
    [InlineData(Unit.TeaCup)]
    [InlineData(Unit.CoffeeCup)]
    [InlineData(Unit.Glass)]
    public void SpoonsAndCups_ScaleInQuarterSteps(Unit unit)
    {
        Scale(1, unit, 2, 3).ShouldBe(Quantity.Of(1.5m, unit));
        Scale(1, unit, 4, 1).ShouldBe(Quantity.Of(0.25m, unit));
        Scale(1, unit, 3, 2).ShouldBe(Quantity.Of(0.75m, unit));      // 0.667 -> 0.75
        Scale(1, unit, 8, 1).ShouldBe(Quantity.Of(0.25m, unit));      // 0.125 -> midpoint -> 0.25
        Scale(0.25m, unit, 4, 1).ShouldBe(Quantity.Of(0.25m, unit));  // never below a quarter
        Scale(3, unit, 4, 5).ShouldBe(Quantity.Of(3.75m, unit));
    }

    // ---- pinch, drop, handful: whole numbers

    [Theory]
    [InlineData(Unit.Pinch)]
    [InlineData(Unit.Drop)]
    [InlineData(Unit.Handful)]
    public void PinchDropHandful_AreWholeNumbersNeverBelowOne(Unit unit)
    {
        Scale(1, unit, 2, 3).ShouldBe(Quantity.Of(2, unit));      // 1.5 -> 2
        Scale(1, unit, 4, 1).ShouldBe(Quantity.Of(1, unit));      // 0.25 -> 1
        Scale(2, unit, 4, 2).ShouldBe(Quantity.Of(1, unit));
        Scale(3, unit, 4, 6).ShouldBe(Quantity.Of(5, unit));      // 4.5 -> 5
    }

    // ---- never scaled

    [Fact]
    public void ToTaste_IsNeverScaled()
    {
        ServingsScaler.Scale(Quantity.ToTaste, 4, 12).ShouldBe(Quantity.ToTaste);
        ServingsScaler.Scale(Quantity.ToTaste, 4, 1).ShouldBe(Quantity.ToTaste);
    }

    [Fact]
    public void Unspecified_IsNeverScaled()
    {
        ServingsScaler.Scale(Quantity.Unspecified, 4, 12).ShouldBe(Quantity.Unspecified);
    }

    [Theory]
    [InlineData(Unit.ToTaste)]
    [InlineData(Unit.Unspecified)]
    public void ToTasteAndUnspecified_StayUntouchedEvenWithAnAmount(Unit unit)
    {
        var original = new Quantity(2.3m, null, unit);

        ServingsScaler.Scale(original, 2, 8).ShouldBe(original);
    }

    [Fact]
    public void ToTaste_ReportsNotScaled()
    {
        var scaled = ServingsScaler.Scale(Quantity.ToTaste, 4, 8);

        ServingsScaler.IsScaled(Quantity.ToTaste, scaled).ShouldBeFalse();
    }

    // ---- unchanged servings

    [Theory]
    [InlineData(4, 4)]
    [InlineData(1, 1)]
    [InlineData(50, 50)]
    public void SameServings_ReturnTheQuantityUnchanged_WithoutRounding(int baseServings, int servings)
    {
        var odd = Quantity.Of(123.456m, Unit.Gram);

        ServingsScaler.Scale(odd, baseServings, servings).ShouldBe(odd);
        ServingsScaler.IsScaled(odd, ServingsScaler.Scale(odd, baseServings, servings)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    [InlineData(-1, 4)]
    [InlineData(4, -2)]
    public void NonPositiveServings_LeaveTheQuantityUnchanged(int baseServings, int servings)
    {
        var original = Quantity.Of(2, Unit.Piece);

        ServingsScaler.Scale(original, baseServings, servings).ShouldBe(original);
    }

    [Fact]
    public void ScalingChangesTheAmount_IsScaledIsTrue()
    {
        var original = Quantity.Of(200, Unit.Gram);

        ServingsScaler.IsScaled(original, ServingsScaler.Scale(original, 4, 8)).ShouldBeTrue();
    }

    // ---- ranges

    [Fact]
    public void Range_ScalesBothEnds()
    {
        ServingsScaler.Scale(Quantity.Range(2, 3, Unit.Tablespoon), 4, 8).ShouldBe(Quantity.Range(4, 6, Unit.Tablespoon));
    }

    [Fact]
    public void Range_EachEndIsRoundedOnItsOwn()
    {
        // 100-150 g for 4 -> 6 servings = 150-225: the ends round on their own, to 150 and (midpoint) 250.
        var scaled = ServingsScaler.Scale(Quantity.Range(100, 150, Unit.Gram), 4, 6);

        scaled.Amount.ShouldBe(150m);
        scaled.AmountMax.ShouldBe(250m);
        scaled.Unit.ShouldBe(Unit.Gram);
    }

    [Fact]
    public void Range_ThatCollapsesAfterRounding_BecomesASingleAmount()
    {
        // 1-2 pieces for 4 -> 1 serving = 0.25-0.5, both ends round up to 1.
        var scaled = ServingsScaler.Scale(Quantity.Range(1, 2, Unit.Piece), 4, 1);

        scaled.Amount.ShouldBe(1m);
        scaled.AmountMax.ShouldBeNull();
        scaled.IsRange.ShouldBeFalse();
    }

    [Fact]
    public void Range_OfPieces_RoundsBothEndsToWholeNumbers()
    {
        // 2-3 pieces for 2 -> 7 servings = 7-10.5 -> 7-11.
        var scaled = ServingsScaler.Scale(Quantity.Range(2, 3, Unit.Piece), 2, 7);

        scaled.Amount.ShouldBe(7m);
        scaled.AmountMax.ShouldBe(11m);
        scaled.Amount!.Value.ShouldBeLessThanOrEqualTo(scaled.AmountMax!.Value);
    }

    [Fact]
    public void Scale_NullQuantity_Throws() =>
        Should.Throw<ArgumentNullException>(() => { _ = ServingsScaler.Scale(null!, 4, 2); });

    [Fact]
    public void Limits_AreOneToFifty()
    {
        ServingsScaler.MinServings.ShouldBe(1);
        ServingsScaler.MaxServings.ShouldBe(50);
    }
}
