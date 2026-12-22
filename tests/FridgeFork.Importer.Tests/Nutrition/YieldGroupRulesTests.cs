using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The deterministic product yield groups of final-weight plan section 2.6. Pure.</summary>
public sealed class YieldGroupRulesTests
{
    [Theory]
    [InlineData("черен пипер", ProductCategory.Pantry, YieldGroup.NoChange)]
    [InlineData("чушки", ProductCategory.Vegetables, YieldGroup.FruitVegetables)]
    [InlineData("яйцевиден домат", ProductCategory.Vegetables, YieldGroup.FruitVegetables)]
    [InlineData("кайма", ProductCategory.MeatAndFish, YieldGroup.MincedMeat)]
    [InlineData("пилешки бульон", ProductCategory.Pantry, YieldGroup.CookingLiquid)]
    [InlineData("бульон на кубчета", ProductCategory.Pantry, YieldGroup.NoChange)]
    [InlineData("зелен фасул", ProductCategory.Vegetables, YieldGroup.Vegetables)]
    [InlineData("бял боб", ProductCategory.Pantry, YieldGroup.DryBeans)]
    public void TheName_GivesTheGroup(string name, ProductCategory category, YieldGroup expected) =>
        YieldGroupRules.Classify(new YieldGroupRuleInput(name, null, category)).Group.ShouldBe(expected);

    [Fact]
    public void AMeatProductWithTheProcessedDefaultAmount_IsProcessedMeat()
    {
        YieldGroupRules.Classify(new YieldGroupRuleInput("свинско филе", null, ProductCategory.MeatAndFish)).Group
            .ShouldBe(YieldGroup.RedMeat);
        YieldGroupRules.Classify(new YieldGroupRuleInput("свинско филе", null, ProductCategory.MeatAndFish, DefaultAmountGrams: 80m)).Group
            .ShouldBe(YieldGroup.ProcessedMeat);
    }
}
