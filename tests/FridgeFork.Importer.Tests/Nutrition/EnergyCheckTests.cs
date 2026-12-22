using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>
/// The energy comparison of a recomputed (EU factors) and a source energy. A gap needs both a relative and an absolute
/// size (more than 5 % and 5 kcal for the informational band; more than 10 % and 10 kcal for the flag), all strict.
/// </summary>
public sealed class EnergyCheckTests
{
    [Theory]
    // The flag: more than 10 % AND more than 10 kcal per 100 g.
    [InlineData("85", "95", true, false)] // 10.53 %, exactly 10 kcal: not flagged (the 5 % band only)
    [InlineData("85", "95.01", true, true)] // 10.54 %, 10.01 kcal: flagged
    [InlineData("88", "100", true, true)] // 12 %, 12 kcal: flagged
    [InlineData("14.9", "18.4", false, false)] // 19 %, 3.5 kcal (lettuce-like): neither band
    [InlineData("14.9", "20.9", true, false)] // 28.7 %, 6 kcal: the 5 % band only
    // The 5 % band: more than 5 % AND more than 5 kcal.
    [InlineData("60", "65", false, false)] // 7.7 %, exactly 5 kcal
    [InlineData("60", "65.01", true, false)] // 7.7 %, 5.01 kcal
    [InlineData("95", "100", false, false)] // exactly 5 %, 5 kcal
    [InlineData("90", "100", true, false)] // exactly 10 %, 10 kcal: band yes, flag no (both strict)
    [InlineData("345", "345.005", false, false)] // negligible
    [InlineData("0", "0", false, false)]
    public void Compare_NeedsBothTheRelativeAndTheAbsoluteGap(string computed, string source, bool above5, bool above10)
    {
        var c = decimal.Parse(computed, System.Globalization.CultureInfo.InvariantCulture);
        var s = decimal.Parse(source, System.Globalization.CultureInfo.InvariantCulture);

        EnergyCheck.Compare(c, s).ShouldSatisfyAllConditions(
            r => r.Above5.ShouldBe(above5),
            r => r.Above10.ShouldBe(above10));

        // Symmetric: the order of the two energies does not matter.
        var swapped = EnergyCheck.Compare(s, c);
        swapped.Above5.ShouldBe(above5);
        swapped.Above10.ShouldBe(above10);
    }

    [Fact]
    public void Compare_RelativeDifference_IsTheGapOverTheLargerEnergy()
    {
        var (relative, _, _) = EnergyCheck.Compare(88m, 100m);

        relative.ShouldBe(0.12m);
    }

    [Fact]
    public void Compare_ZeroAgainstSomething_IsAFullGap()
    {
        var (relative, above5, above10) = EnergyCheck.Compare(0m, 50m);

        relative.ShouldBe(1m);
        above5.ShouldBeTrue();
        above10.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(100, null)]
    [InlineData(null, null)]
    public void Compare_WithAnUnknownEnergy_IsNeverFlagged(int? computed, int? source)
    {
        var result = EnergyCheck.Compare(computed, source);

        result.RelativeDifference.ShouldBeNull();
        result.Above5.ShouldBeFalse();
        result.Above10.ShouldBeFalse();
    }

    [Fact]
    public void TheThresholds_AreTheDocumentedOnes()
    {
        EnergyCheck.InfoRelativeThreshold.ShouldBe(0.05m);
        EnergyCheck.InfoAbsoluteKcal.ShouldBe(5m);
        EnergyCheck.FlagRelativeThreshold.ShouldBe(0.10m);
        EnergyCheck.FlagAbsoluteKcal.ShouldBe(10m);
    }
}
