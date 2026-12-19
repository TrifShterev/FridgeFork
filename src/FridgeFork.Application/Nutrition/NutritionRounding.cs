namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Display rounding of nutrition values (nutrition plan section 5.4), so no value looks more precise than the data.
/// Midpoints round away from zero. Applied only for display: stored values keep 3 decimals.
/// <list type="bullet">
/// <item><b>Energy:</b> nearest 10 kcal; nearest 5 kcal when the value is below 100.</item>
/// <item><b>Grams:</b> whole grams from 10 g; 0.5 g steps from 0.5 g to below 10 g; "&lt; 0.5 g" above 0 and below 0.5 g;
/// exactly 0 stays 0.</item>
/// <item>Null stays null ("not known", shown as "—"). Negative inputs are treated as 0.</item>
/// </list>
/// </summary>
public static class NutritionRounding
{
    /// <summary>Energy for display, kcal.</summary>
    public static decimal? Energy(decimal? kcal)
    {
        if (kcal is not { } value)
        {
            return null;
        }

        value = Math.Max(0m, value);
        return value < 100m ? Step(value, 5m) : Step(value, 10m);
    }

    /// <summary>A gram value for display.</summary>
    public static DisplayGrams? Grams(decimal? grams)
    {
        if (grams is not { } value)
        {
            return null;
        }

        value = Math.Max(0m, value);
        if (value == 0m)
        {
            return new DisplayGrams(0m, false);
        }

        if (value < 0.5m)
        {
            return new DisplayGrams(0.5m, true);
        }

        return new DisplayGrams(value < 10m ? Step(value, 0.5m) : Step(value, 1m), false);
    }

    /// <summary>Every value of <paramref name="values"/> rounded for display.</summary>
    public static DisplayNutrients Display(NutrientValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new DisplayNutrients(
            Energy(values.EnergyKcal),
            Grams(values.ProteinG),
            Grams(values.CarbohydrateG),
            Grams(values.FatG),
            Grams(values.FibreG),
            Grams(values.SugarsG),
            Grams(values.SaltG));
    }

    private static decimal Step(decimal value, decimal step) =>
        Math.Round(value / step, MidpointRounding.AwayFromZero) * step / 1.0000000000000000000000000000m;
}

/// <summary>A gram value rounded for display.</summary>
/// <param name="Value">The rounded grams (0.5 when <paramref name="IsBelowHalf"/>).</param>
/// <param name="IsBelowHalf">True for "&lt; 0.5 g": above 0 and below 0.5 g.</param>
public readonly record struct DisplayGrams(decimal Value, bool IsBelowHalf);

/// <summary>The seven values rounded for display (null = not known).</summary>
public sealed record DisplayNutrients(
    decimal? EnergyKcal,
    DisplayGrams? ProteinG,
    DisplayGrams? CarbohydrateG,
    DisplayGrams? FatG,
    DisplayGrams? FibreG,
    DisplayGrams? SugarsG,
    DisplayGrams? SaltG);
