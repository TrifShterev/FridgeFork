using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>Scoring, ranking and variety of <see cref="MatchingEngine"/>. Pure and in memory.</summary>
public sealed class MatchingEngineTests
{
    private const double Tolerance = 1e-9;
    private readonly MatchingEngine _engine = new();

    private RecipeMatch ScoreOf(TestCatalogue catalogue, string recipe, IReadOnlySet<Guid> fridge)
    {
        var data = catalogue.Index().Current;
        return _engine.Score(data.RecipesById[R(recipe)], data, fridge);
    }

    [Theory]
    [InlineData(0, 0.00)]
    [InlineData(1, 0.05)]
    [InlineData(30, 0.05)]
    [InlineData(31, 0.02)]
    [InlineData(45, 0.02)]
    [InlineData(46, 0.00)]
    [InlineData(180, 0.00)]
    public void Score_TimeBonus_QuickAndShortRecipesGetABonus(int minutes, double bonus)
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], minutes: minutes);

        var match = ScoreOf(catalogue, "r", Fridge("a"));

        // coverage 1 + one used fridge product (0.02) + time bonus
        match.Score.ShouldBe(1d + 0.02 + bonus, Tolerance);
    }

    [Fact]
    public void Score_MissingRequiredProduct_LowersCoverageAndSubtractsAPenalty()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["a", "b"]);

        var match = ScoreOf(catalogue, "r", Fridge("a"));

        match.MatchedRequired.ShouldBe(1);
        match.Coverage.ShouldBe(0.5, Tolerance);
        match.MissingRequired.ShouldBe([P("b")]);
        match.UsedFridge.ShouldBe([P("a")]);
        match.Score.ShouldBe(0.5 - 0.08 + 0.02, Tolerance);
    }

    [Fact]
    public void Score_FridgeUseBonus_IsCappedAtFiveProducts()
    {
        string[] keys = ["a", "b", "c", "d", "e", "f", "g"];
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", keys);

        var match = ScoreOf(catalogue, "r", Fridge(keys));

        match.UsedFridge.Count.ShouldBe(7);
        match.Score.ShouldBe(1d + (0.02 * 5), Tolerance);
    }

    [Fact]
    public void Score_PantryStaplesCountAsMatched_EvenWhenNotInTheFridge()
    {
        var catalogue = new TestCatalogue()
            .Staple("salt")
            .Staple("oil")
            .Recipe("r", Course.Main, "x", ["tomato", "salt", "oil"]);

        var match = ScoreOf(catalogue, "r", Fridge("tomato"));

        match.MatchedRequired.ShouldBe(3);
        match.Coverage.ShouldBe(1d, Tolerance);
        match.MissingRequired.ShouldBeEmpty();
    }

    [Fact]
    public void Score_PantryStaples_NeverAppearInUsedOrMissing()
    {
        var catalogue = new TestCatalogue()
            .Staple("salt")
            .Staple("oil")
            .Recipe("r", Course.Main, "x", ["tomato", "salt", "oil", "basil"]);

        // salt is in the fridge, oil is not, basil is missing.
        var match = ScoreOf(catalogue, "r", Fridge("tomato", "salt"));

        match.UsedFridge.ShouldBe([P("tomato")]);
        match.MissingRequired.ShouldBe([P("basil")]);
        match.MatchedRequired.ShouldBe(3);
    }

    [Fact]
    public void Score_RecipeOfOnlyStaples_UsesNoFridgeProduct()
    {
        var catalogue = new TestCatalogue().Staple("salt").Staple("oil").Recipe("r", Course.Main, "x", ["salt", "oil"]);

        var match = ScoreOf(catalogue, "r", Fridge("salt", "oil", "tomato"));

        match.Coverage.ShouldBe(1d, Tolerance);
        match.UsesFridge.ShouldBeFalse();
    }

    [Fact]
    public void Score_OptionalIngredients_NeverLowerCoverageAndAreNeverMissing()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["a", "b"], optional: ["c", "d"]);

        var withoutOptionals = ScoreOf(catalogue, "r", Fridge("a", "b"));
        var onlyOneRequired = ScoreOf(catalogue, "r", Fridge("a"));

        withoutOptionals.Coverage.ShouldBe(1d, Tolerance);
        withoutOptionals.MissingRequired.ShouldBeEmpty();
        onlyOneRequired.Coverage.ShouldBe(0.5, Tolerance);
        onlyOneRequired.MissingRequired.ShouldBe([P("b")]);
    }

    [Fact]
    public void Score_OptionalIngredientInTheFridge_CountsAsUsedButDoesNotChangeCoverage()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], optional: ["c"]);

        var without = ScoreOf(catalogue, "r", Fridge("a"));
        var with = ScoreOf(catalogue, "r", Fridge("a", "c"));

        with.Coverage.ShouldBe(without.Coverage, Tolerance);
        with.UsedFridge.ShouldBe([P("a"), P("c")]);
        with.Score.ShouldBe(without.Score + 0.02, Tolerance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Index_ProductListedAsBothRequiredAndOptional_CountsAsRequired(bool optionalRowFirst)
    {
        CatalogueIngredientRow required = new(P("a"), IsOptional: false);
        CatalogueIngredientRow optional = new(P("a"), IsOptional: true);
        IReadOnlyList<CatalogueIngredientRow> rows = optionalRowFirst
            ? [optional, required, new(P("b"), IsOptional: false)]
            : [required, optional, new(P("b"), IsOptional: false)];
        var catalogue = new TestCatalogue().RecipeWithIngredients("r", Course.Main, "x", rows);

        var recipe = catalogue.Index().Current.RecipesById[R("r")];
        var match = ScoreOf(catalogue, "r", Fridge("b"));

        recipe.Required.ShouldBe([P("a"), P("b")]);
        recipe.Optional.ShouldBeEmpty();
        match.Coverage.ShouldBe(0.5, Tolerance);
        match.MissingRequired.ShouldBe([P("a")]);
    }

    [Fact]
    public void Rank_DuplicateRequiredRows_AreCountedOnce()
    {
        var rows = new CatalogueIngredientRow[] { new(P("a"), false), new(P("a"), false), new(P("b"), false) };
        var catalogue = new TestCatalogue().RecipeWithIngredients("r", Course.Main, "x", rows);

        var match = ScoreOf(catalogue, "r", Fridge("a"));

        match.Recipe.Required.Count.ShouldBe(2);
        match.Coverage.ShouldBe(0.5, Tolerance);
    }

    [Fact]
    public void Rank_SortsByScoreDescending()
    {
        var catalogue = new TestCatalogue()
            .Recipe("two", Course.Main, "x", ["a", "b"])
            .Recipe("three", Course.Main, "x", ["a", "b", "c"])
            .Recipe("one", Course.Main, "x", ["a"]);

        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a", "b", "c"));

        ranked.Select(m => m.Recipe.Id).ShouldBe([R("three"), R("two"), R("one")]);
    }

    [Fact]
    public void Rank_EqualScores_FewerMinutesFirst()
    {
        // 50 and 55 minutes: neither gets a time bonus, so score and coverage tie.
        var catalogue = new TestCatalogue()
            .Recipe("slow", Course.Main, "x", ["a"], minutes: 55)
            .Recipe("fast", Course.Main, "x", ["a"], minutes: 50);

        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        ranked.Select(m => m.Recipe.Id).ShouldBe([R("fast"), R("slow")]);
    }

    [Fact]
    public void Rank_FullTie_FallsBackToRecipeId()
    {
        var catalogue = new TestCatalogue()
            .Recipe("one", Course.Main, "x", ["a"])
            .Recipe("two", Course.Main, "x", ["a"])
            .Recipe("three", Course.Main, "x", ["a"]);

        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        ranked.Select(m => m.Recipe.Id).ShouldBe(new[] { R("one"), R("two"), R("three") }.Order());
    }

    [Fact]
    public void Rank_IsDeterministic_RegardlessOfLoadOrder()
    {
        var catalogue = new TestCatalogue()
            .Recipe("r1", Course.Main, "x", ["a"], minutes: 50)
            .Recipe("r2", Course.Main, "x", ["a"], minutes: 50)
            .Recipe("r3", Course.Starter, "y", ["a", "b"])
            .Recipe("r4", Course.Dessert, "y", ["b", "z"])
            .Recipe("r5", Course.Dessert, "z", ["c"], minutes: 20);
        var snapshot = catalogue.Snapshot();
        var reversed = new CatalogueSnapshot([.. snapshot.Recipes.Reverse()], [.. snapshot.Products.Reverse()]);
        var forward = new CatalogueIndex(TimeProvider.System);
        forward.Load(snapshot);
        var backward = new CatalogueIndex(TimeProvider.System);
        backward.Load(reversed);
        var fridge = Fridge("a", "b", "c");

        var first = _engine.Rank(forward.Current, fridge).Select(m => m.Recipe.Id).ToList();
        var again = _engine.Rank(forward.Current, fridge).Select(m => m.Recipe.Id).ToList();
        var other = _engine.Rank(backward.Current, fridge).Select(m => m.Recipe.Id).ToList();

        again.ShouldBe(first);
        other.ShouldBe(first);
    }

    [Fact]
    public void PickDiverse_RecipesUsingNoFridgeProduct_AreExcluded()
    {
        // The pantry-only recipe has 100% coverage and would otherwise rank first.
        var catalogue = new TestCatalogue()
            .Staple("salt")
            .Staple("oil")
            .Recipe("pantry-only", Course.Main, "x", ["salt", "oil"], minutes: 10)
            .Recipe("real", Course.Main, "x", ["a", "b", "c", "d"]);
        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        ranked[0].Recipe.Id.ShouldBe(R("pantry-only"));
        var picked = _engine.PickDiverse(ranked, 3);

        picked.Select(m => m.Recipe.Id).ShouldBe([R("real")]);
    }

    [Fact]
    public void PickDiverse_NoCandidateUsesTheFridge_ReturnsNothing()
    {
        var catalogue = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]);
        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("zzz"));

        _engine.PickDiverse(ranked, 3).ShouldBeEmpty();
        _engine.PickDiverse(ranked, 0).ShouldBeEmpty();
    }

    private static TestCatalogue VarietyCatalogue()
    {
        var catalogue = new TestCatalogue();
        for (var i = 1; i <= 8; i++)
        {
            catalogue.Staple("s" + i);
        }

        return catalogue
            // 1.06: uses all three fridge products
            .Recipe("a-main-it", Course.Main, "italian", ["a", "b", "c"])
            // 1.04: a close second of the same cuisine and course
            .Recipe("b-main-it", Course.Main, "italian", ["a", "b"])
            // 0.84: within the 0.25 window (>= 0.81) and a different cuisine and course
            .Recipe("c-starter-fr", Course.Starter, "french", ["a", "s1", "s2", "s3", "s4", "s5", "s6", "s7", "s8", "x"])
            // 0.03: far outside the window
            .Recipe("d-dessert-gr", Course.Dessert, "greek", ["a", "y1", "y2", "y3"]);
    }

    [Fact]
    public void PickDiverse_PrefersAnotherCuisineAndCourse_WithinTheScoreWindow()
    {
        var data = VarietyCatalogue().Index().Current;
        var ranked = _engine.Rank(data, Fridge("a", "b", "c"));

        // Arrange guard: the scenario holds only if these scores hold.
        ranked.Select(m => m.Recipe.Id).ShouldBe([R("a-main-it"), R("b-main-it"), R("c-starter-fr"), R("d-dessert-gr")]);
        ranked[0].Score.ShouldBe(1.06, Tolerance);
        ranked[1].Score.ShouldBe(1.04, Tolerance);
        ranked[2].Score.ShouldBe(0.84, Tolerance);
        ranked[3].Score.ShouldBeLessThan(ranked[0].Score - 0.25);

        var picked = _engine.PickDiverse(ranked, 3);

        picked.Select(m => m.Recipe.Id).ShouldBe([R("a-main-it"), R("c-starter-fr"), R("b-main-it")]);
    }

    [Fact]
    public void PickDiverse_DoesNotSkipAMuchBetterRecipe_ForAFarWorseOneOfAnotherCuisine()
    {
        var data = VarietyCatalogue().Index().Current;
        var ranked = _engine.Rank(data, Fridge("a", "b", "c"))
            .Where(m => m.Recipe.Id != R("c-starter-fr"))
            .ToList();

        // d is a different cuisine and course, but 1.0+ below the best: it must not displace the runner-up.
        var picked = _engine.PickDiverse(ranked, 2);

        picked.Select(m => m.Recipe.Id).ShouldBe([R("a-main-it"), R("b-main-it")]);
    }

    [Fact]
    public void PickDiverse_FillsRemainingSlotsInRankOrder_AfterTheVarietyPool()
    {
        var data = VarietyCatalogue().Index().Current;
        var ranked = _engine.Rank(data, Fridge("a", "b", "c"));

        var picked = _engine.PickDiverse(ranked, 4);

        picked.Select(m => m.Recipe.Id).ShouldBe([R("a-main-it"), R("c-starter-fr"), R("b-main-it"), R("d-dessert-gr")]);
    }

    [Fact]
    public void PickDiverse_FewerCandidatesThanRequested_ReturnsWhatThereIs()
    {
        var catalogue = new TestCatalogue().Recipe("only", Course.Main, "x", ["a"]);
        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        _engine.PickDiverse(ranked, 3).Count.ShouldBe(1);
    }

    [Fact]
    public void PickDiverse_NeverReturnsTheSameRecipeTwice()
    {
        var data = VarietyCatalogue().Index().Current;
        var ranked = _engine.Rank(data, Fridge("a", "b", "c"));

        var picked = _engine.PickDiverse(ranked, 10);

        picked.Select(m => m.Recipe.Id).Distinct().Count().ShouldBe(picked.Count);
    }

    [Fact]
    public void Constructor_NullOptions_Throws() =>
        Should.Throw<ArgumentNullException>(() => { _ = new MatchingEngine(null!); });
}
