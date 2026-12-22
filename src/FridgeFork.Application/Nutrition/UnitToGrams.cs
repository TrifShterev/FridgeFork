using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Turns one ingredient line's quantity into grams of a product (nutrition plan section 5.2). Pure; no I/O.
/// <list type="number">
/// <item><b>Mass:</b> g ×1, kg ×1000 (<see cref="ConversionPath.Mass"/>).</item>
/// <item><b>Volume</b> (ml, l, teaspoon, tablespoon, coffee spoon, teacup, coffee cup, glass, drop):
/// <list type="bullet">
/// <item>a <see cref="NutritionUnitWeightInput"/> for exactly that unit wins (an explicit per-product weight);</item>
/// <item>tablespoon and teaspoon lines then use the matched food's own tablespoon/teaspoon portion directly
/// (spoons of dry goods are usually heaped);</item>
/// <item>otherwise millilitres (<see cref="MillilitresPer"/>) × the product's density: the profile's
/// <c>DensityGPerMl</c> first, else a density derived from the food's volume portions (largest volume first, so
/// <c>L</c>/<c>DL</c> before <c>RKL</c>/<c>TL</c>);</item>
/// <item>no density → <see cref="ConversionFailure.NoDensity"/>. There is <b>no</b> built-in 1 g/ml fallback: a
/// water-like default must be stored on the profile with <see cref="DensitySource.Default"/>.</item>
/// </list></item>
/// <item><b>Countables:</b> the product's unit weight for that unit; then, for <see cref="Unit.Piece"/> only, the food's
/// piece portion (<c>KPL_M</c>, else <c>KPL_VALM</c>, else the mean of the other piece portions); then, for
/// packet/can/jar/bottle only, the Reviewed <c>TypicalPack</c> when it is a mass. Otherwise
/// <see cref="ConversionFailure.NoUnitWeight"/>. Handful, bunch and sprig are per product only.</item>
/// <item><b>Pinch:</b> the product's unit weight when there is one, else a fixed <see cref="PinchGrams"/> g.</item>
/// <item><b>Ranges</b> use the midpoint.</item>
/// <item><b>No amount</b> (<see cref="Unit.Unspecified"/>, <see cref="Unit.ToTaste"/> or a null amount): the product's
/// <see cref="NutritionProductInput.DefaultAmountGrams"/> when it has one (grams for the whole line,
/// <see cref="ConversionPath.DefaultAmount"/>, <see cref="ConversionQuality.Assumed"/>); otherwise
/// <see cref="ConversionFailure.NoAmount"/> and the calculator decides what that costs. A line with an amount never uses
/// the default, also when its own conversion fails.</item>
/// <item><b>Whole products</b> (checked first): a product with <see cref="NutritionProductInput.PortionGramsPerServing"/>
/// converts a <see cref="Unit.Piece"/> line or a line without an amount to base servings × that
/// (<see cref="ConversionPath.PortionPerServing"/>, <see cref="ConversionQuality.Assumed"/>).</item>
/// </list>
/// A failure never returns 0 grams: <see cref="GramsConversion.Grams"/> is null and the reason is set.
/// </summary>
public static class UnitToGrams
{
    /// <summary>A pinch, in grams (plan section 5.2, marked [U]: to be confirmed with the team).</summary>
    public const decimal PinchGrams = 0.4m;

    private const decimal Thousand = 1000m;

    /// <summary>
    /// Millilitres in one unit of a volume unit; null for any other unit. Teaspoon 5, tablespoon 15, coffee spoon 2.5,
    /// Bulgarian teacup 200, coffee cup 100, glass 250 (the sizes documented on <see cref="Unit"/>, decision D11), drop 0.05.
    /// </summary>
    public static decimal? MillilitresPer(Unit unit) => unit switch
    {
        Unit.Millilitre => 1m,
        Unit.Litre => Thousand,
        Unit.Teaspoon => 5m,
        Unit.Tablespoon => 15m,
        Unit.CoffeeSpoon => 2.5m,
        Unit.TeaCup => 200m,
        Unit.CoffeeCup => 100m,
        Unit.Glass => 250m,
        Unit.Drop => 0.05m,
        _ => null,
    };

    /// <summary>Which conversion rules apply to <paramref name="unit"/>.</summary>
    public static UnitFamily FamilyOf(Unit unit) => unit switch
    {
        Unit.Unspecified or Unit.ToTaste => UnitFamily.NoAmount,
        Unit.Gram or Unit.Kilogram => UnitFamily.Mass,
        Unit.Millilitre or Unit.Litre or Unit.Teaspoon or Unit.Tablespoon or Unit.CoffeeSpoon
            or Unit.TeaCup or Unit.CoffeeCup or Unit.Glass or Unit.Drop => UnitFamily.Volume,
        Unit.Pinch => UnitFamily.Pinch,
        _ => UnitFamily.Countable,
    };

    /// <summary>The amount to calculate with: the midpoint of a range, the amount itself, or null when there is none.</summary>
    public static decimal? Midpoint(Quantity quantity)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        if (quantity.Amount is not { } amount)
        {
            return null;
        }

        return quantity.AmountMax is { } max ? (amount + max) / 2m : amount;
    }

    /// <summary>
    /// Converts <paramref name="quantity"/> of <paramref name="product"/> to grams. <paramref name="product"/> may be
    /// null (no profile): mass units still convert, everything else fails with a reason. A line without an amount uses
    /// the product's <see cref="NutritionProductInput.DefaultAmountGrams"/> (the whole line's grams) when it has one.
    /// A product with <see cref="NutritionProductInput.PortionGramsPerServing"/> (bought whole) converts a
    /// <see cref="Unit.Piece"/> line or a line without an amount to <paramref name="baseServings"/> × that, whatever the
    /// piece count (<see cref="ConversionPath.PortionPerServing"/>, <see cref="ConversionQuality.Assumed"/>); it wins over
    /// the unit weight and the default amount. <paramref name="baseServings"/> is the recipe's base servings; the admin
    /// unit view, which has no recipe, uses the default 1 (grams of one serving). Below 1 the portion rule is skipped.
    /// </summary>
    public static GramsConversion Convert(Quantity quantity, NutritionProductInput? product, int baseServings = 1)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        var family = FamilyOf(quantity.Unit);
        if (baseServings >= 1
            && product?.PortionGramsPerServing is { } portion
            && portion > 0m
            && (quantity.Unit == Unit.Piece || family == UnitFamily.NoAmount || quantity.Amount is null))
        {
            return GramsConversion.Ok(baseServings * portion, ConversionPath.PortionPerServing, ConversionQuality.Assumed);
        }

        if (family == UnitFamily.NoAmount || Midpoint(quantity) is not { } amount)
        {
            return product?.DefaultAmountGrams is { } assumed && assumed > 0m
                ? GramsConversion.Ok(assumed, ConversionPath.DefaultAmount, ConversionQuality.Assumed)
                : GramsConversion.Fail(ConversionFailure.NoAmount);
        }

        return family switch
        {
            UnitFamily.Mass => GramsConversion.Ok(quantity.Unit == Unit.Kilogram ? amount * Thousand : amount, ConversionPath.Mass, ConversionQuality.Exact),
            UnitFamily.Volume => Volume(amount, quantity.Unit, product),
            UnitFamily.Pinch => UnitWeight(amount, quantity.Unit, product)
                ?? GramsConversion.Ok(amount * PinchGrams, ConversionPath.FixedPinch, ConversionQuality.Exact),
            _ => Countable(amount, quantity.Unit, product),
        };
    }

    private static GramsConversion Volume(decimal amount, Unit unit, NutritionProductInput? product)
    {
        if (UnitWeight(amount, unit, product) is { } explicitWeight)
        {
            return explicitWeight;
        }

        var portions = product?.Food?.Portions ?? [];
        if (unit is Unit.Tablespoon or Unit.Teaspoon)
        {
            var spoon = portions
                .Where(p => p.Unit == unit && p.Amount > 0m && p.GramWeight > 0m)
                .OrderBy(p => p.Description, StringComparer.Ordinal)
                .FirstOrDefault();
            if (spoon is not null)
            {
                return GramsConversion.Ok(amount * spoon.GramWeight / spoon.Amount, ConversionPath.SpoonPortion, ConversionQuality.Source);
            }
        }

        var millilitres = amount * MillilitresPer(unit)!.Value;
        if (product?.DensityGPerMl is { } density && density > 0m)
        {
            return GramsConversion.Ok(millilitres * density, ConversionPath.ProfileDensity, QualityOf(product.DensitySource));
        }

        var volumePortion = portions
            .Where(p => p.MillilitreVolume is > 0m && p.GramWeight > 0m)
            .OrderByDescending(p => p.MillilitreVolume)
            .ThenBy(p => p.Description, StringComparer.Ordinal)
            .FirstOrDefault();
        if (volumePortion is not null)
        {
            return GramsConversion.Ok(
                millilitres * volumePortion.GramWeight / volumePortion.MillilitreVolume!.Value,
                ConversionPath.PortionDensity,
                ConversionQuality.Source);
        }

        return GramsConversion.Fail(ConversionFailure.NoDensity);
    }

    private static GramsConversion Countable(decimal amount, Unit unit, NutritionProductInput? product)
    {
        if (UnitWeight(amount, unit, product) is { } weight)
        {
            return weight;
        }

        if (unit == Unit.Piece && PieceGrams(product?.Food?.Portions ?? []) is { } piece)
        {
            return GramsConversion.Ok(amount * piece, ConversionPath.PiecePortion, ConversionQuality.Source);
        }

        if ((unit is Unit.Packet or Unit.Can or Unit.Jar or Unit.Bottle) && PackGrams(product?.ReviewedTypicalPack) is { } pack)
        {
            return GramsConversion.Ok(amount * pack, ConversionPath.TypicalPack, ConversionQuality.Admin);
        }

        return GramsConversion.Fail(ConversionFailure.NoUnitWeight);
    }

    /// <summary>The product's own weight for exactly this unit, or null.</summary>
    private static GramsConversion? UnitWeight(decimal amount, Unit unit, NutritionProductInput? product)
    {
        var row = product?.UnitWeights
            .Where(w => w.Unit == unit && w.GramsPerUnit > 0m)
            .OrderByDescending(w => w.Status)
            .ThenByDescending(w => w.Source)
            .FirstOrDefault();
        if (row is null)
        {
            return null;
        }

        var quality = row.Status != UnitWeightStatus.Confirmed
            ? ConversionQuality.Suggested
            : row.Source == UnitWeightSource.Admin ? ConversionQuality.Admin : ConversionQuality.Source;
        return GramsConversion.Ok(amount * row.GramsPerUnit, ConversionPath.UnitWeight, quality);
    }

    /// <summary>Grams of one medium piece from the food's piece portions: KPL_M, else KPL_VALM, else the mean of the rest.</summary>
    private static decimal? PieceGrams(IReadOnlyList<NutritionPortionInput> portions)
    {
        var pieces = portions.Where(p => p.Unit == Unit.Piece && p.Amount > 0m && p.GramWeight > 0m).ToList();
        if (pieces.Count == 0)
        {
            return null;
        }

        var preferred = pieces.FirstOrDefault(p => string.Equals(p.Description, "KPL_M", StringComparison.OrdinalIgnoreCase))
            ?? pieces.FirstOrDefault(p => string.Equals(p.Description, "KPL_VALM", StringComparison.OrdinalIgnoreCase));
        return preferred is not null
            ? preferred.GramWeight / preferred.Amount
            : pieces.Average(p => p.GramWeight / p.Amount);
    }

    /// <summary>Grams in one Reviewed retail pack, only when the pack is a mass (g or kg); the midpoint of a range.</summary>
    private static decimal? PackGrams(Quantity? pack)
    {
        if (pack is null || Midpoint(pack) is not { } amount || amount <= 0m)
        {
            return null;
        }

        return pack.Unit switch
        {
            Unit.Gram => amount,
            Unit.Kilogram => amount * Thousand,
            _ => null,
        };
    }

    private static ConversionQuality QualityOf(DensitySource? source) => source switch
    {
        DensitySource.Portion => ConversionQuality.Source,
        DensitySource.Admin => ConversionQuality.Admin,
        DensitySource.Default => ConversionQuality.Default,
        _ => ConversionQuality.Suggested,
    };
}

/// <summary>The conversion rule family of a <see cref="Unit"/>.</summary>
public enum UnitFamily
{
    /// <summary><see cref="Unit.Unspecified"/> and <see cref="Unit.ToTaste"/>.</summary>
    NoAmount = 0,
    Mass = 1,
    Volume = 2,
    Countable = 3,
    Pinch = 4,
}

/// <summary>Which rule produced the grams (shown in the admin explain view; drives the confidence).</summary>
public enum ConversionPath
{
    /// <summary>Gram or kilogram.</summary>
    Mass = 0,

    /// <summary>The product's <c>ProductUnitWeight</c> for that unit.</summary>
    UnitWeight = 1,

    /// <summary>The food's tablespoon/teaspoon portion, used directly.</summary>
    SpoonPortion = 2,

    /// <summary>Millilitres × the profile's density.</summary>
    ProfileDensity = 3,

    /// <summary>Millilitres × a density derived from the food's volume portions.</summary>
    PortionDensity = 4,

    /// <summary>The food's medium-piece portion.</summary>
    PiecePortion = 5,

    /// <summary>The product's Reviewed typical retail pack (a mass).</summary>
    TypicalPack = 6,

    /// <summary>The fixed pinch weight.</summary>
    FixedPinch = 7,

    /// <summary>A line without an amount: the product's default amount per line (<see cref="NutritionProductInput.DefaultAmountGrams"/>).</summary>
    DefaultAmount = 8,

    /// <summary>
    /// Frying fat counted per serving (<see cref="NutritionCalculator"/>): base servings ×
    /// <see cref="NutritionCalculator.FryingOilMlPerServing"/> ml × density, used when it is less than the line's own
    /// grams, or for a frying line without an amount. Quality <see cref="ConversionQuality.Assumed"/>.
    /// </summary>
    FryingOilPerServing = 9,

    /// <summary>
    /// A product bought whole (a whole fish), counted in pieces or without an amount: base servings ×
    /// <see cref="NutritionProductInput.PortionGramsPerServing"/>. Quality <see cref="ConversionQuality.Assumed"/>.
    /// </summary>
    PortionPerServing = 10,
}

/// <summary>
/// How trustworthy a conversion is. <see cref="Exact"/>, <see cref="Source"/> and <see cref="Admin"/> allow status High;
/// <see cref="Suggested"/>, <see cref="Default"/> and <see cref="Assumed"/> cap it at Medium.
/// </summary>
public enum ConversionQuality
{
    /// <summary>A fixed factor in code (g, kg, the pinch).</summary>
    Exact = 0,

    /// <summary>From a reference source's portion, or a Confirmed weight taken from one.</summary>
    Source = 1,

    /// <summary>Entered or reviewed by an admin (Admin density, Confirmed Admin weight, Reviewed typical pack).</summary>
    Admin = 2,

    /// <summary>An unreviewed (Suggested) weight, or a density with no recorded source.</summary>
    Suggested = 3,

    /// <summary>A default (for example 1 g/ml for water-like products).</summary>
    Default = 4,

    /// <summary>
    /// An assumed amount: the line has no amount ("to taste"), and the product's default amount per line was used
    /// (<see cref="ConversionPath.DefaultAmount"/>); or a per-serving amount replaced the line's own
    /// (<see cref="ConversionPath.FryingOilPerServing"/>, <see cref="ConversionPath.PortionPerServing"/>). Never High.
    /// </summary>
    Assumed = 5,
}

/// <summary>Why a line could not be converted to grams.</summary>
public enum ConversionFailure
{
    /// <summary>No amount (unspecified, to taste, or a null amount), and the product has no default amount per line.</summary>
    NoAmount = 0,

    /// <summary>A volume unit, and the product has no density or matching portion.</summary>
    NoDensity = 1,

    /// <summary>A countable unit, and the product has no weight for it.</summary>
    NoUnitWeight = 2,
}

/// <summary>The result of <see cref="UnitToGrams.Convert"/>: grams and how they were found, or why not.</summary>
/// <param name="Grams">Grams of the whole line (null on failure, never 0 for a failure).</param>
/// <param name="Path">The rule used, or null on failure.</param>
/// <param name="Quality">The conversion's quality, or null on failure.</param>
/// <param name="Failure">Why it failed, or null on success.</param>
public sealed record GramsConversion(decimal? Grams, ConversionPath? Path, ConversionQuality? Quality, ConversionFailure? Failure)
{
    /// <summary>True when the line converted.</summary>
    public bool Succeeded => Grams is not null;

    /// <summary>True for <see cref="ConversionQuality.Exact"/>, <see cref="ConversionQuality.Source"/> and <see cref="ConversionQuality.Admin"/>.</summary>
    public bool IsHighGrade => Quality is ConversionQuality.Exact or ConversionQuality.Source or ConversionQuality.Admin;

    public static GramsConversion Ok(decimal grams, ConversionPath path, ConversionQuality quality) => new(grams, path, quality, null);

    public static GramsConversion Fail(ConversionFailure failure) => new(null, null, null, failure);
}
