using System.Globalization;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// The summing rules of a shopping-list item (pure, no I/O). The theories use a small text notation so a row reads like
/// the rule: <c>"200 g; 150 g"</c> is two source lines, <c>"2-3 tbsp"</c> a range, <c>"taste"</c> / <c>"none"</c> a line
/// without an amount. Expected values are compared as text, so a stray trailing zero ("350.000 g") fails the row.
/// </summary>
public sealed class ShoppingQuantitiesTests
{
    private static readonly Dictionary<string, Unit> Units = new(StringComparer.Ordinal)
    {
        ["g"] = Unit.Gram,
        ["kg"] = Unit.Kilogram,
        ["ml"] = Unit.Millilitre,
        ["l"] = Unit.Litre,
        ["tsp"] = Unit.Teaspoon,
        ["tbsp"] = Unit.Tablespoon,
        ["pcs"] = Unit.Piece,
        ["pinch"] = Unit.Pinch,
        ["bunch"] = Unit.Bunch,
    };

    /// <summary>Parses "200 g", "2-3 tbsp", "taste" and "none" (an unspecified unit without an amount).</summary>
    private static Quantity Parse(string text)
    {
        text = text.Trim();
        if (text == "taste")
        {
            return Quantity.ToTaste;
        }

        if (text == "none")
        {
            return Quantity.Unspecified;
        }

        var parts = text.Split(' ', 2, StringSplitOptions.TrimEntries);
        var bounds = parts[0].Split('-');
        var min = decimal.Parse(bounds[0], CultureInfo.InvariantCulture);
        decimal? max = bounds.Length > 1 ? decimal.Parse(bounds[1], CultureInfo.InvariantCulture) : null;
        return new Quantity(min, max, Units[parts[1]]);
    }

    private static Quantity[] ParseAll(string lines) =>
        lines.Length == 0 ? [] : [.. lines.Split(';', StringSplitOptions.TrimEntries).Select(Parse)];

    /// <summary>"350 g", "3-4 tbsp", "taste"; the decimal text is kept as the sum produced it.</summary>
    private static string Format(Quantity quantity)
    {
        var unit = quantity.Unit switch
        {
            Unit.ToTaste => "taste",
            Unit.Unspecified => "none",
            var u => Units.Single(pair => pair.Value == u).Key,
        };
        if (quantity.Amount is not { } amount)
        {
            return unit;
        }

        var number = amount.ToString(CultureInfo.InvariantCulture);
        if (quantity.AmountMax is { } max)
        {
            number += "-" + max.ToString(CultureInfo.InvariantCulture);
        }

        return quantity.Unit is Unit.ToTaste or Unit.Unspecified ? unit : $"{number} {unit}";
    }

    private static string Combined(string lines) => string.Join("; ", ShoppingQuantities.Combine(ParseAll(lines)).Select(Format));

    // ---------------------------------------------------------------- same unit and exact conversions

    [Theory]
    [InlineData("200 g; 150 g", "350 g")]
    [InlineData("500 g; 0.75 kg", "1.25 kg")]
    [InlineData("600 ml; 0.4 l", "1 l")]
    [InlineData("0.5 kg", "500 g")]
    [InlineData("0.25 l", "250 ml")]
    [InlineData("1 kg", "1 kg")]
    [InlineData("1.5 kg; 500 g", "2 kg")]
    [InlineData("999.9 g", "999.9 g")]
    [InlineData("999 g; 1 g", "1 kg")]
    [InlineData("1.5 l; 500 ml", "2 l")]
    [InlineData("3 pcs; 2 pcs; 1 pcs", "6 pcs")]
    [InlineData("1 bunch; 1 bunch", "2 bunch")]
    [InlineData("100 g", "100 g")]
    public void Combine_SameFamily_SumsExactly_AndShowsKilogramsFromAThousandGrams(string lines, string expected) =>
        Combined(lines).ShouldBe(expected);

    [Theory]
    [InlineData("0.1 kg; 0.2 kg", "300 g")]
    [InlineData("100.50 g; 100.50 g", "201 g")]
    [InlineData("1.250 kg", "1.25 kg")]
    [InlineData("2.500 l", "2.5 l")]
    public void Combine_TrimsTrailingZeros(string lines, string expected) => Combined(lines).ShouldBe(expected);

    [Fact]
    public void Combine_NeverSumsFloatingPointDust()
    {
        // 0.1 + 0.2 in binary floating point is 0.30000000000000004; decimal arithmetic must keep 0.3.
        Combined("0.1 tbsp; 0.2 tbsp").ShouldBe("0.3 tbsp");
    }

    // ---------------------------------------------------------------- ranges

    [Theory]
    [InlineData("2-3 tbsp; 1 tbsp", "3-4 tbsp")]
    [InlineData("1 tbsp; 2-3 tbsp", "3-4 tbsp")]
    [InlineData("1-2 tbsp; 2-3 tbsp", "3-5 tbsp")]
    [InlineData("800-1200 g", "800-1200 g")]
    [InlineData("1000-1500 g", "1-1.5 kg")]
    [InlineData("1-2 kg; 500 g", "1.5-2.5 kg")]
    [InlineData("500-1500 g", "500-1500 g")]
    [InlineData("0.5-1 l; 0.5 l", "1-1.5 l")]
    [InlineData("2-2 tbsp", "2 tbsp")]
    public void Combine_Ranges_AddLowerToLowerAndUpperToUpper_AndTheUnitSwitchFollowsTheLowerBound(string lines, string expected) =>
        Combined(lines).ShouldBe(expected);

    // ---------------------------------------------------------------- lines without an amount

    [Theory]
    [InlineData("taste", "")]
    [InlineData("none", "")]
    [InlineData("taste; none", "")]
    [InlineData("200 g; taste", "200 g")]
    [InlineData("none; 200 g; taste; 150 g", "350 g")]
    [InlineData("", "")]
    public void Combine_IgnoresToTasteAndUnspecified(string lines, string expected) => Combined(lines).ShouldBe(expected);

    [Fact]
    public void Combine_IgnoresAQuantityWithoutAmount_EvenWithARealUnit()
    {
        // "a pinch of salt" parsed without a number: Amount null, unit Pinch.
        var result = ShoppingQuantities.Combine([new Quantity(null, null, Unit.Pinch), Quantity.Of(2, Unit.Pinch)]);

        result.Select(Format).ShouldBe(["2 pinch"]);
    }

    [Fact]
    public void Combine_SkipsNullEntries_AndRejectsNullInput()
    {
        ShoppingQuantities.Combine([null!, Quantity.Of(2, Unit.Gram)]).Select(Format).ShouldBe(["2 g"]);
        Should.Throw<ArgumentNullException>(() => ShoppingQuantities.Combine(null!));
    }

    // ---------------------------------------------------------------- units that never convert

    [Theory]
    [InlineData("200 g; 2 tbsp", "200 g; 2 tbsp")]
    [InlineData("2 tbsp; 200 g", "200 g; 2 tbsp")]
    [InlineData("2 tbsp; 1 tsp", "1 tsp; 2 tbsp")]
    [InlineData("100 ml; 2 tbsp", "100 ml; 2 tbsp")]
    [InlineData("100 g; 100 ml", "100 g; 100 ml")]
    [InlineData("1 bunch; 2 pcs; 3 g", "2 pcs; 3 g; 1 bunch")]
    public void Combine_NeverConvertsSpoonsCupsOrCounts_AndOrdersTheAmountsByUnit(string lines, string expected) =>
        Combined(lines).ShouldBe(expected);

    [Fact]
    public void Combine_MixedUnitsOfTheSameUnitSet_KeepOneAmountPerUnit()
    {
        // 200 g + 2 tbsp + 150 g + 1 tbsp: two amounts, each summed within its own unit.
        Combined("200 g; 2 tbsp; 150 g; 1 tbsp").ShouldBe("350 g; 3 tbsp");
    }

    // ---------------------------------------------------------------- Total

    [Theory]
    [InlineData("200 g; 150 g", "350 g")]
    [InlineData("500 g; 0.75 kg", "1.25 kg")]
    [InlineData("2-3 tbsp; 1 tbsp", "3-4 tbsp")]
    [InlineData("200 g; taste", "200 g")]
    [InlineData("200 g; 2 tbsp", "null")]
    [InlineData("taste", "null")]
    [InlineData("none; taste", "null")]
    [InlineData("", "null")]
    public void Total_IsSetOnlyWhenExactlyOneUnitRemains(string lines, string expected)
    {
        var total = ShoppingQuantities.Total(ParseAll(lines));

        (total is null ? "null" : Format(total)).ShouldBe(expected);
    }

    [Fact]
    public void Total_G_PlusTbsp_HasNoTotal_ButCombineKeepsBothAmounts()
    {
        var lines = ParseAll("200 g; 2 tbsp");

        ShoppingQuantities.Total(lines).ShouldBeNull();
        ShoppingQuantities.Combine(lines).Count.ShouldBe(2);
    }
}
