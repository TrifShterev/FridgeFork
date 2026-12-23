using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Infrastructure.Ai.Fake;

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

    /// <summary>Porridge meals: the importer rules and the fake AI classifier must both call these Meal.</summary>
    private static readonly (string Bg, string En)[] MealNames =
    [
        ("царевично брашно", "Maize flour"),
        ("царевичен грис", "Corn semolina"),
        ("грис", "Semolina"),
        ("полента", "Polenta"),
        ("царевичен шрот", "Cornmeal"),
        ("качамак", "Kachamak"),
        ("x", "Grits"),
        ("x", "Cornmeal"),
        ("x", "Semolina"),
        ("x", "Polenta"),
        ("x", "Instant polenta"), // dry: it still takes up water
    ];

    /// <summary>Flours, starches, ready products and food made from a meal: neither may call these Meal.</summary>
    private static readonly (string Bg, string En)[] NotMealNames =
    [
        ("пшенично брашно", "Wheat flour"),
        ("царевично нишесте", "Cornstarch"),
        ("x", "Masa harina"),
        ("готова полента", "Ready polenta"),
        ("консервирана полента", "Canned polenta"),
        ("x", "Tinned polenta"),
        ("x", "Boiled semolina"),
        ("готвена полента", "x"),
        ("сварена полента", "x"),
        ("варена царевица", "Boiled corn"),
        ("паста от грис", "Semolina pasta"),
        ("царевичен хляб", "Cornmeal bread"),
        ("грисов пудинг", "Semolina pudding"),
    ];

    public static TheoryData<string, string> Meals => Data(MealNames);

    public static TheoryData<string, string> NotMeals => Data(NotMealNames);

    private static TheoryData<string, string> Data((string Bg, string En)[] names)
    {
        var data = new TheoryData<string, string>();
        foreach (var (bg, en) in names)
        {
            data.Add(bg, en);
        }

        return data;
    }

    private static YieldGroup? ImporterGroup(string bg, string en) =>
        YieldGroupRules.Classify(new YieldGroupRuleInput(bg, en, ProductCategory.Pantry)).Group;

    private static string FakeGroup(string bg, string en) =>
        FakeYieldGroupRules.Classify(new YieldGroupItemPayload("p", bg, en, "", "", "")).YieldGroup;

    [Theory]
    [MemberData(nameof(Meals))]
    public void APorridgeMeal_IsMeal_ForTheRulesAndTheFake(string bg, string en)
    {
        ImporterGroup(bg, en).ShouldBe(YieldGroup.Meal);
        FakeGroup(bg, en).ShouldBe(nameof(YieldGroup.Meal));
    }

    [Theory]
    [MemberData(nameof(NotMeals))]
    public void FloursAndMadeFoods_AreNotMeal_ForTheRulesAndTheFake(string bg, string en)
    {
        ImporterGroup(bg, en).ShouldNotBe(YieldGroup.Meal);
        FakeGroup(bg, en).ShouldNotBe(nameof(YieldGroup.Meal));
    }

    [Theory]
    [InlineData("консервирана полента", "Canned polenta")]
    [InlineData("x", "Tinned polenta")]
    [InlineData("x", "Boiled polenta")]
    [InlineData("x", "Boiled semolina")]
    [InlineData("готвена полента", "x")]
    [InlineData("сварена полента", "x")]
    public void TheFake_CallsCannedAndCookedMeals_NoChange(string bg, string en) =>
        FakeGroup(bg, en).ShouldBe(nameof(YieldGroup.NoChange));

    [Fact]
    public void AMeatProductWithTheProcessedDefaultAmount_IsProcessedMeat()
    {
        YieldGroupRules.Classify(new YieldGroupRuleInput("свинско филе", null, ProductCategory.MeatAndFish)).Group
            .ShouldBe(YieldGroup.RedMeat);
        YieldGroupRules.Classify(new YieldGroupRuleInput("свинско филе", null, ProductCategory.MeatAndFish, DefaultAmountGrams: 80m)).Group
            .ShouldBe(YieldGroup.ProcessedMeat);
    }
}
