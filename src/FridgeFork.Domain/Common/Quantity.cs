namespace FridgeFork.Domain.Common;

/// <summary>
/// An amount with a unit, optionally a range: "2 - 3 с.л." is 2 to 3 tablespoons.
/// <see cref="Amount"/> is null when no number was given ("на вкус", "няколко стръка").
/// Immutable value object; persisted as a complex type (three columns).
/// </summary>
public sealed record Quantity
{
    public Quantity(decimal? amount, decimal? amountMax, Unit unit)
    {
        if (amount is < 0 || amountMax is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Amounts cannot be negative.");
        }

        if (amount is null && amountMax is not null)
        {
            throw new ArgumentException("A range needs a lower bound.", nameof(amountMax));
        }

        if (amount is not null && amountMax is not null && amountMax < amount)
        {
            throw new ArgumentException("The upper bound of a range cannot be below the lower bound.", nameof(amountMax));
        }

        Amount = amount;
        AmountMax = amountMax == amount ? null : amountMax;
        Unit = unit;
    }

    /// <summary>The amount, or the lower bound of a range. Null when unspecified.</summary>
    public decimal? Amount { get; }

    /// <summary>The upper bound of a range, or null.</summary>
    public decimal? AmountMax { get; }

    public Unit Unit { get; }

    public bool IsRange => AmountMax is not null;

    /// <summary>False for "to taste" and unspecified amounts, which servings scaling leaves alone.</summary>
    public bool IsScalable => Amount is not null && Unit is not (Unit.ToTaste or Unit.Unspecified);

    public static Quantity Unspecified { get; } = new(null, null, Unit.Unspecified);

    public static Quantity ToTaste { get; } = new(null, null, Unit.ToTaste);

    public static Quantity Of(decimal amount, Unit unit) => new(amount, null, unit);

    public static Quantity Range(decimal min, decimal max, Unit unit) => new(min, max, unit);
}
