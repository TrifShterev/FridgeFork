using FridgeFork.Application.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>EU energy factors (Regulation 1169/2011 Annex XIV).</summary>
public sealed class EnergyFactorsTests
{
    [Fact]
    public void TheFactors_AreTheEuAnnexXivValues()
    {
        EnergyFactors.Protein.ShouldBe(4m);
        EnergyFactors.AvailableCarbohydrate.ShouldBe(4m);
        EnergyFactors.Fat.ShouldBe(9m);
        EnergyFactors.Fibre.ShouldBe(2m);
        EnergyFactors.Alcohol.ShouldBe(7m);
        EnergyFactors.OrganicAcids.ShouldBe(3m);
        EnergyFactors.Polyols.ShouldBe(2.4m);
        EnergyFactors.KjPerKcal.ShouldBe(4.184m);
    }

    [Fact]
    public void Kcal_SumsEveryComponentWithItsFactor()
    {
        // 10*4 + 20*4 + 5*9 + 3*2 + 2*7 + 1*3 + 4*2.4 = 40 + 80 + 45 + 6 + 14 + 3 + 9.6
        EnergyFactors.Kcal(10m, 20m, 5m, 3m, 2m, 1m, 4m).ShouldBe(197.6m);
    }

    [Fact]
    public void Kcal_TreatsNullFibreAlcoholAcidsAndPolyolsAsZero() =>
        EnergyFactors.Kcal(10m, 20m, 5m).ShouldBe(165m);

    [Theory]
    [InlineData(null, 1, 1)]
    [InlineData(1, null, 1)]
    [InlineData(1, 1, null)]
    public void Kcal_IsNull_WhenProteinCarbohydrateOrFatIsUnknown(int? protein, int? carbs, int? fat) =>
        EnergyFactors.Kcal(protein, carbs, fat, 5m, 5m, 5m, 5m).ShouldBeNull();

    [Fact]
    public void KcalFromKj_DividesBy4184() =>
        EnergyFactors.KcalFromKj(418.4m).ShouldBe(100m);

    [Theory]
    [InlineData(20, 3, 17)]
    [InlineData(20, null, 20)]
    [InlineData(2, 5, 0)]
    [InlineData(0, 0, 0)]
    public void ByDifference_MinusFibre_FlooredAtZero_NullFibreCountsAsZero(int cho, int? fibre, int expected) =>
        EnergyFactors.AvailableCarbohydrateFromByDifference(cho, fibre).ShouldBe(expected);

    [Fact]
    public void ByDifference_IsNull_WhenTheValueIsNull() =>
        EnergyFactors.AvailableCarbohydrateFromByDifference(null, 3m).ShouldBeNull();
}
