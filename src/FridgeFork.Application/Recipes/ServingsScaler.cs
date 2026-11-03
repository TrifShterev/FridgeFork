using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Recipes;

/// <summary>
/// Linear servings scaling: <c>amount × servings ÷ baseServings</c>, then rounded per unit so the result reads like
/// a recipe. Ranges scale both bounds. "To taste" and unspecified amounts are never scaled.
/// <list type="table">
/// <item><term>Countable units (piece, clove, head, bunch, sprig, leaf, packet, can, jar, cube, slice, bottle)</term>
/// <description>Whole numbers (eggs stay whole), never below 1. If the original amount was fractional (½ head), halves are kept.</description></item>
/// <item><term>Gram, millilitre</term><description>50-unit steps from 100 up; 10-unit steps below 100; never below 5.</description></item>
/// <item><term>Kilogram, litre</term><description>0.05 steps (50 g / 50 ml), never below 0.05.</description></item>
/// <item><term>Spoons, cups, glasses</term><description>Quarter steps, never below ¼.</description></item>
/// <item><term>Pinch, drop, handful</term><description>Whole numbers, never below 1.</description></item>
/// </list>
/// Midpoints round away from zero. When <c>servings == baseServings</c> the quantity is returned unchanged.
/// </summary>
public static class ServingsScaler
{
    public const int MinServings = 1;
    public const int MaxServings = 50;

    /// <summary>Scales <paramref name="quantity"/> from <paramref name="baseServings"/> to <paramref name="servings"/>.</summary>
    public static Quantity Scale(Quantity quantity, int baseServings, int servings)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        if (baseServings <= 0 || servings <= 0 || servings == baseServings || !quantity.IsScalable)
        {
            return quantity;
        }

        // Multiply before dividing: a precomputed factor (1/3 = 0.333…) loses exact midpoints
        // (285 g × 1 ÷ 3 is exactly 95, which rounds away from zero to 100).
        var min = Round(quantity.Amount!.Value * servings / baseServings, quantity.Unit, quantity.Amount.Value);
        decimal? max = quantity.AmountMax is { } upper ? Round(upper * servings / baseServings, quantity.Unit, upper) : null;
        if (max is not null && max < min)
        {
            max = min;
        }

        return new Quantity(min, max, quantity.Unit);
    }

    /// <summary>True when scaling can change the amount (used to flag lines that were scaled).</summary>
    public static bool IsScaled(Quantity original, Quantity scaled) => original != scaled;

    private static decimal Round(decimal value, Unit unit, decimal original) => unit switch
    {
        Unit.Piece or Unit.Clove or Unit.Head or Unit.Bunch or Unit.Sprig or Unit.Leaf or Unit.Packet
            or Unit.Can or Unit.Jar or Unit.Cube or Unit.Slice or Unit.Bottle =>
            decimal.Truncate(original) == original ? Step(value, 1m, 1m) : Step(value, 0.5m, 0.5m),
        Unit.Gram or Unit.Millilitre => value >= 100m ? Step(value, 50m, 50m) : Step(value, 10m, 5m),
        Unit.Kilogram or Unit.Litre => Step(value, 0.05m, 0.05m),
        Unit.Teaspoon or Unit.Tablespoon or Unit.CoffeeSpoon or Unit.TeaCup or Unit.CoffeeCup or Unit.Glass =>
            Step(value, 0.25m, 0.25m),
        Unit.Pinch or Unit.Drop or Unit.Handful => Step(value, 1m, 1m),
        _ => Math.Round(value, 2, MidpointRounding.AwayFromZero),
    };

    private static decimal Step(decimal value, decimal step, decimal floor)
    {
        var rounded = Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
        return Math.Max(rounded, floor) / 1.0000000000000000000000000000m;
    }
}
