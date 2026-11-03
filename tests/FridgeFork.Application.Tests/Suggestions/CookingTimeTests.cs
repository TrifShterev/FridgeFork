using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>
/// The "cooking time" filter in the pure suggestion code: <see cref="CookingTimeRange"/>, <see cref="MatchingEngine.Rank"/>,
/// <see cref="MenuBuilder"/> and <see cref="LocalSuggestionEngine"/>. In memory, no database.
/// </summary>
public sealed class CookingTimeTests
{
    private static readonly string[] Fridge6 = ["f1", "f2", "f3", "f4", "f5", "f6"];

    private static string[] Use(int k) => [.. Fridge6.Take(k)];

    // ---------------------------------------------------------------- CookingTimeRange

    [Theory]
    // no bound: the filter is off, so even an unknown time (0) is included
    [InlineData(null, null, 0, true)]
    [InlineData(null, null, 1, true)]
    [InlineData(null, null, 5000, true)]
    // max only: inclusive, 0 excluded
    [InlineData(null, 15, 0, false)]
    [InlineData(null, 15, 1, true)]
    [InlineData(null, 15, 14, true)]
    [InlineData(null, 15, 15, true)]
    [InlineData(null, 15, 16, false)]
    // min only: inclusive, 0 excluded
    [InlineData(121, null, 0, false)]
    [InlineData(121, null, 120, false)]
    [InlineData(121, null, 121, true)]
    [InlineData(121, null, 5000, true)]
    // both: inclusive on both ends
    [InlineData(10, 16, 9, false)]
    [InlineData(10, 16, 10, true)]
    [InlineData(10, 16, 16, true)]
    [InlineData(10, 16, 17, false)]
    [InlineData(10, 16, 0, false)]
    // min = max
    [InlineData(15, 15, 14, false)]
    [InlineData(15, 15, 15, true)]
    [InlineData(15, 15, 16, false)]
    public void Includes_BoundsAreInclusive_AndZeroIsExcludedOnlyWhenABoundIsSet(int? min, int? max, int minutes, bool expected) =>
        new CookingTimeRange(min, max).Includes(minutes).ShouldBe(expected);

    [Fact]
    public void Default_IsOff() => default(CookingTimeRange).IsSet.ShouldBeFalse();

    [Theory]
    [InlineData(1, null)]
    [InlineData(null, 1)]
    [InlineData(1, 2)]
    public void IsSet_WhenEitherBoundIsSet(int? min, int? max) => new CookingTimeRange(min, max).IsSet.ShouldBeTrue();

    // ---------------------------------------------------------------- MatchingEngine.Rank

    private static TestCatalogue Timed() => new TestCatalogue()
        .Recipe("zero", Course.Main, "x", ["a"], minutes: 0)
        .Recipe("m10", Course.Main, "x", ["a"], minutes: 10)
        .Recipe("m15", Course.Main, "x", ["a"], minutes: 15)
        .Recipe("m16", Course.Main, "x", ["a"], minutes: 16)
        .Recipe("m30", Course.Main, "x", ["a"], minutes: 30)
        .Recipe("m121", Course.Main, "x", ["a"], minutes: 121)
        .Recipe("m200", Course.Main, "x", ["a"], minutes: 200);

    [Fact]
    public void Rank_DefaultRange_IsTheSameAsNoRangeAtAll()
    {
        var data = Timed().Index().Current;
        var engine = new MatchingEngine();

        var without = engine.Rank(data, Fridge("a"));
        var withDefault = engine.Rank(data, Fridge("a"), default);
        var withExplicitNulls = engine.Rank(data, Fridge("a"), new CookingTimeRange(null, null));

        without.Count.ShouldBe(7);
        withDefault.Select(m => m.Recipe.Id).ShouldBe(without.Select(m => m.Recipe.Id));
        withExplicitNulls.Select(m => m.Recipe.Id).ShouldBe(without.Select(m => m.Recipe.Id));
        withDefault.Select(m => m.Score).ShouldBe(without.Select(m => m.Score));
        without.Select(m => m.Recipe.Minutes).ShouldContain(0);
    }

    [Theory]
    [InlineData(null, 15, new[] { 10, 15 })]
    [InlineData(null, 30, new[] { 10, 15, 16, 30 })]
    [InlineData(15, null, new[] { 15, 16, 30, 121, 200 })]
    [InlineData(121, null, new[] { 121, 200 })]
    [InlineData(10, 16, new[] { 10, 15, 16 })]
    [InlineData(15, 15, new[] { 15 })]
    [InlineData(1, 1440, new[] { 10, 15, 16, 30, 121, 200 })]
    [InlineData(500, 600, new int[0])]
    public void Rank_WithARange_KeepsOnlyInRangeRecipes_AndNeverZeroMinuteOnes(int? min, int? max, int[] expectedMinutes)
    {
        var data = Timed().Index().Current;

        var ranked = new MatchingEngine().Rank(data, Fridge("a"), new CookingTimeRange(min, max));

        ranked.Select(m => m.Recipe.Minutes).Order().ShouldBe(expectedMinutes);
        ranked.ShouldAllBe(m => m.Recipe.Minutes > 0);
    }

    [Fact]
    public void Rank_WithARange_DoesNotChangeTheScoreOfTheSurvivors()
    {
        var data = Timed().Index().Current;
        var engine = new MatchingEngine();
        var all = engine.Rank(data, Fridge("a")).ToDictionary(m => m.Recipe.Id, m => m.Score);

        var filtered = engine.Rank(data, Fridge("a"), new CookingTimeRange(null, 30));

        filtered.ShouldNotBeEmpty();
        filtered.ShouldAllBe(m => all[m.Recipe.Id] == m.Score);
    }

    // ---------------------------------------------------------------- MenuBuilder

    [Fact]
    public void Menus_BuiltFromRankedInRange_NeverContainAnOutOfRangeRecipe_AndBorrowInRange()
    {
        var catalogue = new TestCatalogue()
            // cuisine a: the strongest dessert is out of range (100 min), so a borrows b's dessert
            .Recipe("a-starter", Course.Starter, "a", Use(3), minutes: 10)
            .Recipe("a-main", Course.Main, "a", Use(3), minutes: 20)
            .Recipe("a-dessert", Course.Dessert, "a", Use(5), minutes: 100)
            .Recipe("b-dessert", Course.Dessert, "b", Use(2), minutes: 15)
            .Recipe("b-dessert-slow", Course.Dessert, "b", Use(4), minutes: 90);
        var data = catalogue.Index().Current;
        var matching = new MatchingEngine();
        var range = new CookingTimeRange(null, 30);

        var unfiltered = new MenuBuilder().Build(matching.Rank(data, Fridge(Fridge6)), 3);
        var menus = new MenuBuilder().Build(matching.Rank(data, Fridge(Fridge6), range), 3);

        unfiltered.ShouldContain(m => m.Dessert.Recipe.Id == R("a-dessert"));
        menus.ShouldNotBeEmpty();
        var menu = menus[0];
        menu.Cuisine.ShouldBe("a");
        menu.Dessert.Recipe.Id.ShouldBe(R("b-dessert"));
        menu.BorrowedCourses.ShouldBe([Course.Dessert]);
        menus.SelectMany(m => m.Courses).ShouldAllBe(c => range.Includes(c.Recipe.Minutes));
        menus.ShouldAllBe(m => m.TotalMinutes <= 90);
    }

    // ---------------------------------------------------------------- LocalSuggestionEngine

    private static readonly string[] Kitchen8 = ["tomato", "basil", "garlic", "egg", "milk", "flour", "rice", "cheese"];

    /// <summary>Same shape as the engine tests' kitchen, plus two zero-minute recipes and long ones.</summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Staple("salt")
        .Recipe("bruschetta", Course.Starter, "italian", ["tomato", "basil", "garlic"], minutes: 15)
        .Recipe("pasta", Course.Main, "italian", ["tomato", "garlic", "flour", "cheese", "salt"], minutes: 25)
        .Recipe("panna-cotta", Course.Dessert, "italian", ["milk", "egg"], minutes: 20)
        .Recipe("quiche", Course.Starter, "french", ["egg", "milk", "cheese"], minutes: 50)
        .Recipe("ratatouille", Course.Main, "french", ["tomato", "garlic", "rice"], minutes: 70)
        .Recipe("crepes", Course.Dessert, "french", ["flour", "milk", "egg"], minutes: 25)
        .Recipe("greek-salad", Course.Starter, "greek", ["tomato", "cheese"], minutes: 10)
        .Recipe("moussaka", Course.Main, "greek", ["tomato", "garlic", "milk", "cheese"], minutes: 90)
        .Recipe("rice-pudding", Course.Dessert, "greek", ["milk", "rice"], minutes: 0)
        .Recipe("unknown-time", Course.Main, "italian", ["tomato", "garlic", "milk", "egg", "cheese"], minutes: 0);

    private static LocalSuggestionEngine EngineFor(TestCatalogue catalogue) =>
        new(catalogue.Index(), new MatchingEngine(), new MenuBuilder());

    private static SuggestionQuery Query(int? min, int? max, params string[] fridge) =>
        new(Language.En, Items(fridge)) { MinMinutes = min, MaxMinutes = max };

    [Fact]
    public async Task Suggest_WithARange_EveryRecipeCardAndEveryMenuCourseIsInRange()
    {
        var engine = EngineFor(Kitchen());
        var range = new CookingTimeRange(null, 30);

        var response = await engine.SuggestAsync(Query(null, 30, Kitchen8), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.RecipesAndMenus);
        response.Recipes.ShouldNotBeEmpty();
        response.Recipes.ShouldAllBe(c => range.Includes(c.Minutes));
        response.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert }).ShouldAllBe(c => range.Includes(c.Minutes));
        response.Menus.ShouldAllBe(m => m.TotalMinutes == m.Starter.Minutes + m.Main.Minutes + m.Dessert.Minutes);
    }

    [Fact]
    public async Task Suggest_WithTheWidestRange_NeverReturnsZeroMinuteRecipes()
    {
        var engine = EngineFor(Kitchen());

        var filtered = await engine.SuggestAsync(Query(1, 1440, Kitchen8), TestContext.Current.CancellationToken);

        filtered.Recipes.ShouldAllBe(c => c.Minutes > 0);
        filtered.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert }).ShouldAllBe(c => c.Minutes > 0);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(500, null)]
    [InlineData(200, 300)]
    public async Task Suggest_ARangeThatExcludesEverything_KeepsTheNormalGate_WithEmptyLists(int? min, int? max)
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(min, max, Kitchen8), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.RecipesAndMenus);
        response.ProductCount.ShouldBe(8);
        response.Recipes.ShouldBeEmpty();
        response.Menus.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(3, SuggestionGate.Recipes)]
    [InlineData(5, SuggestionGate.Recipes)]
    [InlineData(6, SuggestionGate.RecipesAndMenus)]
    public async Task Suggest_ARangeThatExcludesEverything_KeepsTheGateOfTheProductCount(int products, SuggestionGate gate)
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(null, 5, [.. Kitchen8.Take(products)]), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(gate);
        response.Recipes.ShouldBeEmpty();
        response.Menus.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Suggest_FewerThanThreeProducts_IsStillAHint_WithATimeFilter(int products)
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(null, 30, [.. Kitchen8.Take(products)]), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.Hint);
        response.Recipes.ShouldBeEmpty();
        response.Menus.ShouldBeEmpty();
    }

    [Fact]
    public async Task Suggest_MinOnly_KeepsOnlyLongRecipes()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(50, null, Kitchen8), TestContext.Current.CancellationToken);

        response.Recipes.ShouldNotBeEmpty();
        response.Recipes.ShouldAllBe(c => c.Minutes >= 50);
    }

    [Fact]
    public async Task Suggest_NoRange_IsUnchanged_AndMayIncludeUnknownTimeRecipes()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(null, null, Kitchen8), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.RecipesAndMenus);
        response.Recipes.Count.ShouldBe(3);
        response.Menus.Count.ShouldBe(3);
    }

    [Fact]
    public void SuggestionQuery_CookingTime_ReflectsTheBounds()
    {
        Query(null, null, "a").CookingTime.IsSet.ShouldBeFalse();
        Query(121, null, "a").CookingTime.ShouldBe(new CookingTimeRange(121, null));
        Query(null, 30, "a").CookingTime.ShouldBe(new CookingTimeRange(null, 30));
    }
}
