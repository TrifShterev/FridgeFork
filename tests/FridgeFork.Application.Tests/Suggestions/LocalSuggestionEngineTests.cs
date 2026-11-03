using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>The local engine end to end, in memory: gates, cards, menus, unknown ids, languages.</summary>
public sealed class LocalSuggestionEngineTests
{
    private static readonly string[] Fridge8 = ["tomato", "basil", "garlic", "egg", "milk", "flour", "rice", "cheese"];

    /// <summary>Three cuisines with a starter, a main and a dessert each; every ingredient is one of the eight above or salt.</summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Staple("salt")
        .Recipe("bruschetta", Course.Starter, "italian", ["tomato", "basil", "garlic"], minutes: 15)
        .Recipe("pasta", Course.Main, "italian", ["tomato", "garlic", "flour", "cheese", "salt"], minutes: 40)
        .Recipe("panna-cotta", Course.Dessert, "italian", ["milk", "egg"], minutes: 20)
        .Recipe("quiche", Course.Starter, "french", ["egg", "milk", "cheese"], minutes: 50)
        .Recipe("ratatouille", Course.Main, "french", ["tomato", "garlic", "rice"], minutes: 70)
        .Recipe("crepes", Course.Dessert, "french", ["flour", "milk", "egg"], minutes: 25)
        .Recipe("greek-salad", Course.Starter, "greek", ["tomato", "cheese"], minutes: 10)
        .Recipe("moussaka", Course.Main, "greek", ["tomato", "garlic", "milk", "cheese"], minutes: 90)
        .Recipe("rice-pudding", Course.Dessert, "greek", ["milk", "rice"], minutes: 45);

    private static LocalSuggestionEngine EngineFor(TestCatalogue catalogue) =>
        new(catalogue.Index(), new MatchingEngine(), new MenuBuilder());

    private static SuggestionQuery Query(Language language, params string[] fridge) => new(language, Items(fridge));

    [Theory]
    [InlineData(0, SuggestionGate.Hint, 0, 0)]
    [InlineData(1, SuggestionGate.Hint, 0, 0)]
    [InlineData(2, SuggestionGate.Hint, 0, 0)]
    [InlineData(3, SuggestionGate.Recipes, 3, 0)]
    [InlineData(4, SuggestionGate.Recipes, 3, 0)]
    [InlineData(5, SuggestionGate.Recipes, 3, 0)]
    [InlineData(6, SuggestionGate.RecipesAndMenus, 3, 3)]
    [InlineData(7, SuggestionGate.RecipesAndMenus, 3, 3)]
    [InlineData(8, SuggestionGate.RecipesAndMenus, 3, 3)]
    public async Task Suggest_GatesOnTheNumberOfProducts(int products, SuggestionGate gate, int recipes, int menus)
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(Language.En, [.. Fridge8.Take(products)]), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(gate);
        response.ProductCount.ShouldBe(products);
        response.Source.ShouldBe(SuggestionSource.Local);
        response.Recipes.Count.ShouldBe(recipes);
        response.Menus.Count.ShouldBe(menus);
        response.IgnoredProductIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task Suggest_TwoProducts_IsAHintWithEmptyLists_EvenThoughRecipesExist()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(Language.En, "tomato", "garlic"), TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.Hint);
        response.Recipes.ShouldBeEmpty();
        response.Menus.ShouldBeEmpty();
    }

    [Fact]
    public async Task Suggest_DuplicateProducts_AreMergedBeforeCounting()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(Language.En, "tomato", "tomato", "basil"), TestContext.Current.CancellationToken);

        response.ProductCount.ShouldBe(2);
        response.Gate.ShouldBe(SuggestionGate.Hint);
    }

    [Fact]
    public async Task Suggest_PantryStapleInTheFridge_CountsTowardTheGate()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(Language.En, "salt", "tomato", "garlic"), TestContext.Current.CancellationToken);

        response.ProductCount.ShouldBe(3);
        response.Gate.ShouldBe(SuggestionGate.Recipes);
    }

    [Fact]
    public async Task Suggest_PantryStaples_NeverAppearInUsedProductIdsOrMissing()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(
            Query(Language.En, "salt", "tomato", "garlic", "flour", "cheese", "basil"), TestContext.Current.CancellationToken);

        var pasta = response.Recipes.Concat(response.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert }))
            .First(r => r.RecipeId == R("pasta"));
        pasta.UsedProductIds.ShouldNotContain(P("salt"));
        pasta.Missing.ShouldBeEmpty();
        pasta.Coverage.ShouldBe(1d);
        pasta.RequiredCount.ShouldBe(5);
        pasta.MatchedCount.ShouldBe(5);
    }

    [Fact]
    public async Task Suggest_PantryStapleNotInTheFridge_IsNeverListedAsMissing()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(
            Query(Language.En, "tomato", "garlic", "flour", "cheese", "basil", "egg"), TestContext.Current.CancellationToken);

        var all = response.Recipes.Concat(response.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert })).ToList();
        all.SelectMany(r => r.Missing).Select(m => m.ProductId).ShouldNotContain(P("salt"));
        response.Menus.SelectMany(m => m.Missing).Select(m => m.ProductId).ShouldNotContain(P("salt"));
    }

    [Fact]
    public async Task Suggest_UnknownProductIds_AreIgnoredAndNotCounted()
    {
        var engine = EngineFor(Kitchen());
        var unknown = Guid.Parse("deadbeef-0000-0000-0000-000000000001");
        var query = new SuggestionQuery(
            Language.En,
            [new(P("tomato")), new(unknown), new(P("basil")), new(unknown), new(P("garlic"))]);

        var response = await engine.SuggestAsync(query, TestContext.Current.CancellationToken);

        response.ProductCount.ShouldBe(3);
        response.Gate.ShouldBe(SuggestionGate.Recipes);
        response.IgnoredProductIds.ShouldBe([unknown]);
    }

    [Fact]
    public async Task Suggest_OnlyUnknownProducts_IsAHintAndEveryIdIsIgnored()
    {
        var engine = EngineFor(Kitchen());
        Guid[] unknown = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var query = new SuggestionQuery(Language.En, [.. unknown.Select(id => new FridgeItemDto(id))]);

        var response = await engine.SuggestAsync(query, TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.Hint);
        response.ProductCount.ShouldBe(0);
        response.IgnoredProductIds.ShouldBe(unknown);
    }

    [Fact]
    public async Task Suggest_SameFridge_GivesTheSameAnswerEveryTime()
    {
        var engine = EngineFor(Kitchen());
        var query = Query(Language.En, [.. Fridge8]);

        var first = await engine.SuggestAsync(query, TestContext.Current.CancellationToken);
        var second = await engine.SuggestAsync(query, TestContext.Current.CancellationToken);

        Ids(second).ShouldBe(Ids(first));
    }

    [Fact]
    public async Task Suggest_DoesNotDependOnTheOrderTheCatalogueOrTheFridgeWasLoadedIn()
    {
        var snapshot = Kitchen().Snapshot();
        var forward = new CatalogueIndex(TimeProvider.System);
        forward.Load(snapshot);
        var backward = new CatalogueIndex(TimeProvider.System);
        backward.Load(new CatalogueSnapshot([.. snapshot.Recipes.Reverse()], [.. snapshot.Products.Reverse()]));

        var first = await new LocalSuggestionEngine(forward, new MatchingEngine(), new MenuBuilder())
            .SuggestAsync(Query(Language.En, [.. Fridge8]), TestContext.Current.CancellationToken);
        var second = await new LocalSuggestionEngine(backward, new MatchingEngine(), new MenuBuilder())
            .SuggestAsync(Query(Language.En, [.. Enumerable.Reverse(Fridge8)]), TestContext.Current.CancellationToken);

        Ids(second).ShouldBe(Ids(first));
    }

    [Fact]
    public async Task Suggest_Menus_HaveThreeDistinctCuisinesAndNoRepeatedRecipe()
    {
        var engine = EngineFor(Kitchen());

        var response = await engine.SuggestAsync(Query(Language.En, [.. Fridge8.Take(6)]), TestContext.Current.CancellationToken);

        response.Menus.Select(m => m.Cuisine).Distinct().Count().ShouldBe(3);
        var ids = response.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert }).Select(c => c.RecipeId).ToList();
        ids.Distinct().Count().ShouldBe(ids.Count);
        response.Menus.Select(m => m.MenuId).Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task Suggest_MenuCard_TotalMinutesIsTheSumAndMissingHasNoDuplicates()
    {
        var catalogue = new TestCatalogue()
            .Products("a1", "a2", "a3", "a4", "a5")
            .Product("x", names: AllNames("х-bg", "x-en", "x-fi"))
            .Recipe("s", Course.Starter, "it", ["tomato", "x"], minutes: 15)
            .Recipe("m", Course.Main, "it", ["tomato", "x"], minutes: 50)
            .Recipe("d", Course.Dessert, "it", ["tomato", "y"], minutes: 25);
        string[] fridge = ["tomato", "a1", "a2", "a3", "a4", "a5"];
        var engine = EngineFor(catalogue);

        var response = await engine.SuggestAsync(Query(Language.En, fridge), TestContext.Current.CancellationToken);

        var menu = response.Menus.ShouldHaveSingleItem();
        menu.TotalMinutes.ShouldBe(90);
        menu.Missing.Select(m => m.ProductId).ShouldBe([P("x"), P("y")]);
        menu.Missing[0].Name.ShouldBe("x-en");
    }

    [Theory]
    [InlineData(Language.Bg, "pasta bg", "сирене")]
    [InlineData(Language.En, "pasta en", "cheese")]
    [InlineData(Language.Fi, "pasta fi", "juusto")]
    public async Task Suggest_TitlesAndMissingNames_AreInTheRequestedLanguage(Language language, string title, string cheese)
    {
        var catalogue = new TestCatalogue()
            .Products("b", "c")
            .Product("cheese", names: AllNames("сирене", "cheese", "juusto"))
            .Recipe("pasta", Course.Main, "italian", ["tomato", "cheese"]);
        var engine = EngineFor(catalogue);

        var response = await engine.SuggestAsync(Query(language, "tomato", "b", "c"), TestContext.Current.CancellationToken);

        var card = response.Recipes.ShouldHaveSingleItem();
        card.Title.ShouldBe(title);
        card.Language.ShouldBe(language);
        card.Missing.ShouldHaveSingleItem().Name.ShouldBe(cheese);
    }

    [Fact]
    public async Task Suggest_Card_CarriesTheRecipeFieldsAndRoundsCoverageToThreeDecimals()
    {
        var catalogue = new TestCatalogue()
            .Products("c")
            .Recipe("r", Course.Main, "italian", ["a", "b", "x"], minutes: 35);
        var engine = EngineFor(catalogue);

        var response = await engine.SuggestAsync(Query(Language.En, "a", "b", "c"), TestContext.Current.CancellationToken);

        var card = response.Recipes.ShouldHaveSingleItem();
        card.RecipeId.ShouldBe(R("r"));
        card.Slug.ShouldBe("r");
        card.Origin.ShouldBe(Origin.Catalogue);
        card.Course.ShouldBe(Course.Main);
        card.Cuisine.ShouldBe("italian");
        card.Minutes.ShouldBe(35);
        card.Coverage.ShouldBe(0.667);
        card.RequiredCount.ShouldBe(3);
        card.MatchedCount.ShouldBe(2);
        card.UsedProductIds.ShouldBe([P("a"), P("b")]);
        card.Missing.Select(m => m.ProductId).ShouldBe([P("x")]);
    }

    [Fact]
    public async Task Suggest_RecipeWithoutEnglishAndFinnishReview_IsNeverSuggested()
    {
        IReadOnlyList<CatalogueRecipeTextRow> draftEnglish =
        [
            new(Language.Bg, "bg", TranslationStatus.Source),
            new(Language.En, "en", TranslationStatus.Draft),
            new(Language.Fi, "fi", TranslationStatus.Reviewed),
        ];
        var catalogue = new TestCatalogue()
            .Recipe("hidden", Course.Main, "italian", ["a", "b", "c"], translations: draftEnglish)
            .Recipe("shown", Course.Main, "italian", ["a"]);
        var engine = EngineFor(catalogue);

        var response = await engine.SuggestAsync(Query(Language.Bg, "a", "b", "c"), TestContext.Current.CancellationToken);

        response.Recipes.Select(r => r.RecipeId).ShouldBe([R("shown")]);
    }

    [Fact]
    public async Task Suggest_BeforeTheIndexIsLoaded_ThrowsCatalogueNotReady()
    {
        var engine = new LocalSuggestionEngine(new CatalogueIndex(TimeProvider.System), new MatchingEngine(), new MenuBuilder());

        var thrown = await Record.ExceptionAsync(() => engine.SuggestAsync(Query(Language.En, "a", "b", "c"), TestContext.Current.CancellationToken));

        thrown.ShouldBeOfType<CatalogueNotReadyException>();
    }

    [Fact]
    public void Suggest_NullQuery_Throws()
    {
        var engine = EngineFor(Kitchen());

        Should.Throw<ArgumentNullException>(() => { _ = engine.SuggestAsync(null!, TestContext.Current.CancellationToken); });
    }

    [Theory]
    [InlineData(0, SuggestionGate.Hint)]
    [InlineData(2, SuggestionGate.Hint)]
    [InlineData(3, SuggestionGate.Recipes)]
    [InlineData(5, SuggestionGate.Recipes)]
    [InlineData(6, SuggestionGate.RecipesAndMenus)]
    [InlineData(100, SuggestionGate.RecipesAndMenus)]
    public void SuggestionRules_GateFor_FollowsTheThresholds(int count, SuggestionGate expected) =>
        SuggestionRules.GateFor(count).ShouldBe(expected);

    private static List<Guid> Ids(SuggestionsResponse response) =>
    [
        .. response.Recipes.Select(r => r.RecipeId),
        .. response.Menus.Select(m => m.MenuId),
        .. response.Menus.SelectMany(m => new[] { m.Starter, m.Main, m.Dessert }).Select(c => c.RecipeId),
    ];
}
