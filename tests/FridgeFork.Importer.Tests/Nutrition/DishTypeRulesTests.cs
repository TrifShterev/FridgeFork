using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The deterministic dish types of final-weight plan section 2.4. Pure.</summary>
public sealed class DishTypeRulesTests
{
    private static DishRuleResult Classify(
        string? bg = null,
        string? en = null,
        Course? course = Course.Main,
        string[]? steps = null,
        string[]? ingredients = null,
        YieldGroup[]? groups = null) =>
        DishTypeRules.Classify(new DishTypeRuleInput(
            course,
            null,
            bg,
            en,
            bg is null ? [] : steps ?? [],
            bg is null ? steps ?? [] : [],
            ingredients ?? [],
            groups ?? []));

    [Fact]
    public void ADrink_IsNoCook_WhateverTheSteps() =>
        Classify("Топъл шоколад", course: Course.Drink, steps: ["Сварете 10 минути."]).DishType.ShouldBe(DishType.NoCook);

    [Theory]
    [InlineData("Крем супа от тиква", DishType.Soup)]
    [InlineData("Пилешка яхния", DishType.Stew)]
    [InlineData("Доматен сос", DishType.Sauce)]
    public void ABulgarianTitle_GivesTheDish(string title, DishType expected) =>
        Classify(title).DishType.ShouldBe(expected);

    [Fact]
    public void APastaSalad_IsLeftUnsure() =>
        Classify("Макаронена салата", course: Course.Side, groups: [YieldGroup.Pasta]).DishType.ShouldBeNull();

    [Fact]
    public void RicePudding_IsNotAMilkPudding() =>
        Classify(en: "Rice Pudding", course: Course.Dessert).DishType.ShouldBe(DishType.RicePudding);

    [Fact]
    public void ACakeWithMarmalade_IsNotJam() =>
        Classify("Торта с мармалад", course: Course.Dessert, steps: ["Печете 40 минути."], ingredients: ["брашно", "мармалад"])
            .DishType.ShouldBe(DishType.Cake);

    [Fact]
    public void FryingThenALongerBake_IsOven() =>
        Classify("Пиле по селски", steps: ["Запържете лука.", "Печете 40 минути."]).DishType.ShouldBe(DishType.Oven);

    [Fact]
    public void NoCookingWords_IsNoCook() =>
        Classify("Бърза закуска", steps: ["Нарежете зеленчуците и разбъркайте."]).DishType.ShouldBe(DishType.NoCook);

    [Fact]
    public void NoSteps_IsUnsure() => Classify("Бърза закуска").DishType.ShouldBeNull();

    // ---------------------------------------------------------------- fix 1: biscuits

    [Fact]
    public void Sable_WithFlour_IsBiscuits() =>
        Classify("Шоколадово-фъстъкови сабле", course: Course.Dessert, ingredients: ["брашно", "фъстъци"])
            .DishType.ShouldBe(DishType.Biscuits);

    [Fact]
    public void ShortbreadTart_StaysATart() =>
        Classify(en: "Shortbread Tart", course: Course.Dessert, ingredients: ["flour"]).DishType.ShouldBe(DishType.Tart);

    // ---------------------------------------------------------------- fix 2: soups and stews by name

    [Fact]
    public void StracciatellaWithBroth_IsSoup() =>
        Classify("Страчатела с даши", ingredients: ["вода", "даши"], groups: [YieldGroup.CookingLiquid]).DishType.ShouldBe(DishType.Soup);

    [Fact]
    public void Gumbo_IsStew() => Classify("Гъмбо с пиле").DishType.ShouldBe(DishType.Stew);

    [Fact]
    public void StracciatellaWithoutALiquid_IsNotSoup() =>
        Classify(en: "Stracciatella", course: Course.Dessert, steps: ["Freeze the cream."], groups: [YieldGroup.NoChange])
            .DishType.ShouldNotBe(DishType.Soup);

    // ---------------------------------------------------------------- fix 3: boil needs something drained

    [Fact]
    public void DrainedPasta_IsBoil() =>
        Classify("Фетучини с масло", steps: ["Сварете пастата и отцедете."], groups: [YieldGroup.Pasta]).DishType.ShouldBe(DishType.Boil);

    [Fact]
    public void DrainedTapioca_IsUnsure() =>
        Classify("Тапиока с мляко", course: Course.Dessert, steps: ["Сварете тапиоката и отцедете."], groups: [YieldGroup.NoChange])
            .DishType.ShouldBeNull();

    [Fact]
    public void LiverWithStrainedRiceOnly_IsUnsure() =>
        Classify("Дроб по селски", steps: ["Сварете дроба.", "Добавете прецедения ориз."], groups: [YieldGroup.Offal, YieldGroup.Rice])
            .DishType.ShouldBeNull();

    // ---------------------------------------------------------------- fix 4: served in its sauce

    [Fact]
    public void AMainInItsSauce_IsStew() =>
        Classify("Кюфтета с бял сос и чесън в тенджера", steps: ["Сварете 20 минути."], groups: [YieldGroup.MincedMeat])
            .DishType.ShouldBe(DishType.Stew);

    [Fact]
    public void SpaghettiWithSauce_IsNotStew() =>
        Classify("Спагети с доматен сос", steps: ["Сварете спагетите и отцедете."], groups: [YieldGroup.Pasta])
            .DishType.ShouldNotBe(DishType.Stew);

    // ---------------------------------------------------------------- fix 5: steam

    [Fact]
    public void SteamedFish_IsSteam() =>
        Classify("Риба на пара", steps: ["Пригответе рибата на пара 15 минути."], groups: [YieldGroup.Fish]).DishType.ShouldBe(DishType.Steam);

    [Theory]
    [InlineData("Chicken Parcels", "Carefully open; steam will escape.")]
    [InlineData("Chicken Parcels", "Open carefully, as steam will escape.")]
    [InlineData("Instant Pot Fish", "Steam for 5 minutes.")]
    [InlineData("Fish Parcels", "Steam in the Instant Pot for 5 minutes.")]
    public void EscapingSteam_OrAPressureCooker_IsNotSteam(string title, string step) =>
        Classify(en: title, steps: [step], groups: [YieldGroup.Fish]).DishType.ShouldNotBe(DishType.Steam);

    // ---------------------------------------------------------------- fix 6: pies without dough

    [Fact]
    public void APieOfRibsWithoutDough_IsOven() =>
        Classify("Крехки ребра Свити Пай", steps: ["Печете 90 минути."], ingredients: ["свински ребра"], groups: [YieldGroup.RedMeat])
            .DishType.ShouldBe(DishType.Oven);

    [Fact]
    public void ASpaghettiPie_IsOven_EvenWithFlour() =>
        Classify("Спагети пай", steps: ["Печете 30 минути."], ingredients: ["спагети", "брашно"], groups: [YieldGroup.Pasta])
            .DishType.ShouldBe(DishType.Oven);

    // ---------------------------------------------------------------- fix 7: pickles

    [Fact]
    public void PickledPeppers_AreNoCook() =>
        Classify("Кисели люти чушки", course: Course.Side, steps: ["Сварете саламурата и залейте чушките."], groups: [YieldGroup.FruitVegetables])
            .DishType.ShouldBe(DishType.NoCook);

    [Fact]
    public void SweetAndSourPorkRolls_AreNotNoCook() =>
        Classify("Сладко-кисели свински рулца", steps: ["Запържете рулцата.", "Печете 30 минути."], groups: [YieldGroup.RedMeat])
            .DishType.ShouldBe(DishType.Oven);
}
