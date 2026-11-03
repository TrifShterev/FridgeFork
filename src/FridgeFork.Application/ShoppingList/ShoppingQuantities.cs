using FridgeFork.Domain.Common;

namespace FridgeFork.Application.ShoppingList;

/// <summary>
/// Sums the amounts of a shopping-list item (pure, no I/O):
/// <list type="bullet">
/// <item>Quantities without an amount (<see cref="Unit.Unspecified"/>, <see cref="Unit.ToTaste"/>, or a null
/// <see cref="Quantity.Amount"/>) are ignored.</item>
/// <item>Amounts are summed per unit. Grams and kilograms convert exactly (×1000), as do millilitres and litres;
/// spoons, cups, glasses and every other unit are never converted, so "2 tbsp" and "100 ml" stay two amounts.</item>
/// <item>Ranges add lower bound to lower bound and upper bound to upper bound; a single amount counts as both bounds
/// ("2–3 tbsp" + "1 tbsp" = "3–4 tbsp").</item>
/// <item>A gram sum whose lower bound is 1000 or more is shown in kilograms, a millilitre sum likewise in litres;
/// below that the sum stays in grams / millilitres (so "0.5 kg" alone reads "500 g").</item>
/// <item>Results are ordered by unit (<see cref="Unit"/> value), trailing zeros trimmed.</item>
/// </list>
/// </summary>
public static class ShoppingQuantities
{
    private const decimal Thousand = 1000m;

    /// <summary>The summed amounts, one per unit (empty when no quantity carries an amount).</summary>
    public static IReadOnlyList<Quantity> Combine(IEnumerable<Quantity> quantities)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        var sums = new Dictionary<Unit, (decimal Min, decimal Max)>();
        foreach (var quantity in quantities)
        {
            if (quantity?.Amount is not { } amount || quantity.Unit is Unit.Unspecified or Unit.ToTaste)
            {
                continue;
            }

            var (unit, factor) = BaseOf(quantity.Unit);
            var min = amount * factor;
            var max = (quantity.AmountMax ?? amount) * factor;
            sums[unit] = sums.TryGetValue(unit, out var sum) ? (sum.Min + min, sum.Max + max) : (min, max);
        }

        return [.. sums.Select(pair => Normalise(pair.Key, pair.Value.Min, pair.Value.Max)).OrderBy(q => q.Unit)];
    }

    /// <summary>The single total when <see cref="Combine"/> leaves exactly one amount, otherwise null (no amounts, or mixed units).</summary>
    public static Quantity? Total(IEnumerable<Quantity> quantities)
    {
        var combined = Combine(quantities);
        return combined.Count == 1 ? combined[0] : null;
    }

    private static (Unit Unit, decimal Factor) BaseOf(Unit unit) => unit switch
    {
        Unit.Kilogram => (Unit.Gram, Thousand),
        Unit.Litre => (Unit.Millilitre, Thousand),
        _ => (unit, 1m),
    };

    private static Quantity Normalise(Unit unit, decimal min, decimal max)
    {
        if (min >= Thousand && unit is Unit.Gram or Unit.Millilitre)
        {
            unit = unit == Unit.Gram ? Unit.Kilogram : Unit.Litre;
            min /= Thousand;
            max /= Thousand;
        }

        return new Quantity(Trim(min), Trim(max), unit);
    }

    /// <summary>200.000 → 200, 1.500 → 1.5 (the database stores three decimals).</summary>
    private static decimal Trim(decimal value) => value / 1.0000000000000000000000000000m;
}
