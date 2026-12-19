using FridgeFork.Application.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>Display rounding of nutrition values: energy to 5 or 10 kcal, grams to whole grams or half grams.</summary>
public sealed class NutritionRoundingTests
{
    [Theory]
    [InlineData("97.4", "95")]
    [InlineData("97.5", "100")]
    [InlineData("99.99", "100")]
    [InlineData("100", "100")]
    [InlineData("104.9", "100")]
    [InlineData("105", "110")]
    [InlineData("2.4", "0")]
    [InlineData("2.5", "5")]
    [InlineData("0", "0")]
    [InlineData("-8", "0")]
    public void Energy_RoundsToFiveBelowAHundredAndToTenAbove(string kcal, string expected) =>
        NutritionRounding.Energy(decimal.Parse(kcal, System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Energy_NullStaysNull() => NutritionRounding.Energy(null).ShouldBeNull();

    [Theory]
    [InlineData("0", "0", false)]
    [InlineData("0.01", "0.5", true)]
    [InlineData("0.3", "0.5", true)]
    [InlineData("0.49", "0.5", true)]
    [InlineData("0.5", "0.5", false)]
    [InlineData("0.74", "0.5", false)]
    [InlineData("0.75", "1", false)]
    [InlineData("9.74", "9.5", false)]
    [InlineData("9.76", "10", false)]
    [InlineData("10", "10", false)]
    [InlineData("10.4", "10", false)]
    [InlineData("10.5", "11", false)]
    [InlineData("-2", "0", false)]
    public void Grams_RoundsInHalfGramsBelowTenAndWholeGramsFromTen(string grams, string expected, bool belowHalf)
    {
        var result = NutritionRounding.Grams(decimal.Parse(grams, System.Globalization.CultureInfo.InvariantCulture));

        result.ShouldNotBeNull();
        result.Value.Value.ShouldBe(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
        result.Value.IsBelowHalf.ShouldBe(belowHalf);
    }

    [Fact]
    public void Grams_NullStaysNull() => NutritionRounding.Grams(null).ShouldBeNull();

    [Fact]
    public void Display_RoundsAllSevenValues_AndKeepsNullsNull()
    {
        var display = NutritionRounding.Display(new NutrientValues(237.084m, 9.76m, 0.3m, null, 3m, 0m, 10.5m));

        display.EnergyKcal.ShouldBe(240m);
        display.ProteinG.ShouldBe(new DisplayGrams(10m, false));
        display.CarbohydrateG.ShouldBe(new DisplayGrams(0.5m, true));
        display.FatG.ShouldBeNull();
        display.FibreG.ShouldBe(new DisplayGrams(3m, false));
        display.SugarsG.ShouldBe(new DisplayGrams(0m, false));
        display.SaltG.ShouldBe(new DisplayGrams(11m, false));
    }
}
