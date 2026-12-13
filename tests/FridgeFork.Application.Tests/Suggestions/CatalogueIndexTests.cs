using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>The in-memory <see cref="CatalogueIndex"/>: loading, listing rules, partial updates.</summary>
public sealed class CatalogueIndexTests
{
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CatalogueSnapshot Empty => CatalogueSnapshot.Empty;

    // ---- lifecycle

    [Fact]
    public void Current_BeforeTheFirstLoad_ThrowsCatalogueNotReady()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        index.IsReady.ShouldBeFalse();
        index.Snapshot.ShouldBeNull();
        Should.Throw<CatalogueNotReadyException>(() => { _ = index.Current; });
    }

    [Fact]
    public void Load_MakesTheIndexReadyAndStampsTheLoadTime()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var index = new CatalogueIndex(clock);

        index.Load(new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]).Snapshot());

        index.IsReady.ShouldBeTrue();
        index.Current.LoadedAt.ShouldBe(clock.Now);
        index.Current.Recipes.Count.ShouldBe(1);
    }

    [Fact]
    public void Load_ReplacesEverythingThatWasThereBefore()
    {
        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(new TestCatalogue().Recipe("old", Course.Main, "x", ["a"]).Snapshot());

        index.Load(new TestCatalogue().Recipe("new", Course.Main, "x", ["b"]).Snapshot());

        index.Current.RecipesById.Keys.ShouldBe([R("new")]);
        index.Current.Products.ContainsKey(P("a")).ShouldBeFalse();
    }

    [Fact]
    public void Load_NullSnapshot_Throws()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        Should.Throw<ArgumentNullException>(() => index.Load(null!));
    }

    [Fact]
    public void Load_EmptySnapshot_IsReadyWithNothingInIt()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        index.Load(Empty);

        index.IsReady.ShouldBeTrue();
        index.Current.Recipes.ShouldBeEmpty();
        index.Current.Products.ShouldBeEmpty();
    }

    // ---- which recipes are listed

    [Fact]
    public void Recipes_NeedBulgarianSourceAndEnglishAndFinnishReviewed()
    {
        IReadOnlyList<CatalogueRecipeTextRow> Texts3(TranslationStatus en, TranslationStatus fi) =>
        [
            new(Language.Bg, "bg", TranslationStatus.Source),
            new(Language.En, "en", en),
            new(Language.Fi, "fi", fi),
        ];

        var catalogue = new TestCatalogue()
            .Recipe("ok", Course.Main, "x", ["a"])
            .Recipe("en-draft", Course.Main, "x", ["a"], translations: Texts3(TranslationStatus.Draft, TranslationStatus.Reviewed))
            .Recipe("fi-draft", Course.Main, "x", ["a"], translations: Texts3(TranslationStatus.Reviewed, TranslationStatus.Draft))
            .Recipe("en-machine", Course.Main, "x", ["a"], translations: Texts3(TranslationStatus.Machine, TranslationStatus.Reviewed))
            .Recipe(
                "no-fi",
                Course.Main,
                "x",
                ["a"],
                translations:
                [
                    new(Language.Bg, "bg", TranslationStatus.Source),
                    new(Language.En, "en", TranslationStatus.Reviewed),
                ])
            .Recipe("bg-only", Course.Main, "x", ["a"], translations: [new(Language.Bg, "bg", TranslationStatus.Source)]);

        var index = catalogue.Index();

        index.Current.Recipes.Select(r => r.Id).ShouldBe([R("ok")]);
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public void Recipes_ThatAreNotPublic_AreNotListed(Visibility visibility)
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], visibility: visibility).Index();

        index.Current.Recipes.ShouldBeEmpty();
    }

    [Fact]
    public void Recipes_WithOnlyOptionalIngredients_AreNotListed()
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", required: [], optional: ["a"]).Index();

        index.Current.Recipes.ShouldBeEmpty();
    }

    [Fact]
    public void Recipes_WithoutASlug_AreNotListed()
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], slug: "  ").Index();

        index.Current.Recipes.ShouldBeEmpty();
    }

    [Fact]
    public void Recipes_AreOrderedById_AndFoundByIdAndSlug()
    {
        var index = new TestCatalogue()
            .Recipe("one", Course.Main, "x", ["a"], slug: "uno")
            .Recipe("two", Course.Main, "x", ["a"], slug: "dos")
            .Recipe("three", Course.Main, "x", ["a"], slug: "tres")
            .Index();

        index.Current.Recipes.Select(r => r.Id).ShouldBe(new[] { R("one"), R("two"), R("three") }.Order());
        index.Current.RecipesBySlug["dos"].Id.ShouldBe(R("two"));
        index.Current.RecipesById[R("three")].Slug.ShouldBe("tres");
        index.Current.RecipesBySlug.ContainsKey("two").ShouldBeFalse();
    }

    [Fact]
    public void Recipe_CuisineIsTrimmedAndLowerCased_AndBlankMeansNone()
    {
        var index = new TestCatalogue()
            .Recipe("a", Course.Main, "  Italian ", ["x"])
            .Recipe("b", Course.Main, "   ", ["x"])
            .Recipe("c", Course.Main, null, ["x"])
            .Index();

        index.Current.RecipesById[R("a")].Cuisine.ShouldBe("italian");
        index.Current.RecipesById[R("b")].Cuisine.ShouldBeNull();
        index.Current.RecipesById[R("c")].Cuisine.ShouldBeNull();
    }

    [Fact]
    public void UserRecipe_ShowsMachineTranslationsButNotDrafts_AndFallsBackToTheSourceLanguage()
    {
        IReadOnlyList<CatalogueRecipeTextRow> texts =
        [
            new(Language.Bg, "българско", TranslationStatus.Source),
            new(Language.En, "english", TranslationStatus.Machine),
            new(Language.Fi, "suomi", TranslationStatus.Draft),
        ];
        var index = new TestCatalogue().Recipe("w", Course.Main, "x", ["a"], origin: Origin.User, translations: texts).Index();

        var recipe = index.Current.RecipesById[R("w")];

        recipe.Titles.Keys.Order().ShouldBe([Language.Bg, Language.En]);
        recipe.TitleIn(Language.En).ShouldBe("english");
        recipe.ServedLanguage(Language.Fi).ShouldBe(Language.Bg);
        recipe.TitleIn(Language.Fi).ShouldBe("българско");
    }

    [Fact]
    public void CatalogueRecipe_TitlesCarryOnlyShownTranslations()
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]).Index();

        index.Current.RecipesById[R("r")].Titles.Keys.Order().ShouldBe([Language.Bg, Language.En, Language.Fi]);
    }

    // ---- product usage

    [Fact]
    public void ProductUsage_CountsListedRecipesOnly_AndCountsOptionalIngredients()
    {
        var catalogue = new TestCatalogue()
            .Recipe("r1", Course.Main, "x", ["a", "b"])
            .Recipe("r2", Course.Main, "x", ["a"], optional: ["b"])
            .Recipe("hidden", Course.Main, "x", ["a", "c"], visibility: Visibility.Pending);

        var products = catalogue.Index().Current.Products;

        products[P("a")].UsageCount.ShouldBe(2);
        products[P("b")].UsageCount.ShouldBe(2);
        products[P("c")].UsageCount.ShouldBe(0);
    }

    // ---- products

    [Fact]
    public void Product_Names_KeepOnlyShownTranslations_AndFallBackToBulgarian()
    {
        var catalogue = new TestCatalogue().Product(
            "cheese",
            names:
            [
                Name(Language.Bg, "сирене", TranslationStatus.Source),
                Name(Language.En, "cheese", TranslationStatus.Draft),
                Name(Language.Fi, "juusto", TranslationStatus.Machine),
            ]);

        var product = catalogue.Index().Current.Products[P("cheese")];

        product.Names.Keys.ShouldBe([Language.Bg]);
        product.NameIn(Language.En).ShouldBe("сирене");
        product.NameIn(Language.Fi).ShouldBe("сирене");
        product.NameIn(Language.Bg).ShouldBe("сирене");
    }

    [Fact]
    public void Product_WithNoShownName_StillHasAFallbackName()
    {
        var catalogue = new TestCatalogue().Product("x", names: [Name(Language.En, "only draft", TranslationStatus.Draft)]);

        var product = catalogue.Index().Current.Products[P("x")];

        product.Names.ShouldBeEmpty();
        product.NameIn(Language.Bg).ShouldBe("only draft");
    }

    // ---- Apply

    [Fact]
    public void Apply_AddsNewRecipesAndProducts()
    {
        var index = new TestCatalogue().Recipe("old", Course.Main, "x", ["a"]).Index();
        var changes = new TestCatalogue()
            .Product("new-product", names: AllNames("new product"))
            .Recipe("added", Course.Main, "x", ["new-product"])
            .Snapshot();

        index.Apply(changes, [R("added")]);

        index.Current.RecipesById.ContainsKey(R("added")).ShouldBeTrue();
        index.Current.RecipesById.ContainsKey(R("old")).ShouldBeTrue();
        index.Current.SearchIn(Language.En).Search("new prod", null, 5).ShouldHaveSingleItem().Product.Id.ShouldBe(P("new-product"));
    }

    [Fact]
    public void Apply_RemovesTheRefreshedRecipes_ThatAreNotInTheChanges()
    {
        var index = new TestCatalogue()
            .Recipe("keep", Course.Main, "x", ["a"])
            .Recipe("deleted", Course.Main, "x", ["a"])
            .Index();

        index.Apply(Empty, [R("deleted")]);

        index.Current.RecipesById.Keys.ShouldBe([R("keep")]);
    }

    [Fact]
    public void Apply_ARecipeThatBecameHidden_Disappears()
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]).Index();
        var hidden = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], visibility: Visibility.Pending).Snapshot();

        index.Apply(hidden, [R("r")]);

        index.Current.Recipes.ShouldBeEmpty();
    }

    [Fact]
    public void Apply_ARecipeThatGotItsReview_AppearsInTheListing()
    {
        IReadOnlyList<CatalogueRecipeTextRow> draft =
        [
            new(Language.Bg, "bg", TranslationStatus.Source),
            new(Language.En, "en", TranslationStatus.Draft),
            new(Language.Fi, "fi", TranslationStatus.Reviewed),
        ];
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], translations: draft).Index();
        index.Current.Recipes.ShouldBeEmpty();

        index.Apply(new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]).Snapshot(), [R("r")]);

        index.Current.Recipes.Select(r => r.Id).ShouldBe([R("r")]);
    }

    [Fact]
    public void Apply_ReplacesAChangedRecipe()
    {
        var index = new TestCatalogue().Recipe("r", Course.Main, "x", ["a"], minutes: 30).Index();

        index.Apply(new TestCatalogue().Recipe("r", Course.Dessert, "y", ["a"], minutes: 99).Snapshot(), [R("r")]);

        var recipe = index.Current.RecipesById[R("r")];
        recipe.Minutes.ShouldBe(99);
        recipe.Course.ShouldBe(Course.Dessert);
        recipe.Cuisine.ShouldBe("y");
        index.Current.Recipes.Count.ShouldBe(1);
    }

    [Fact]
    public void Apply_ReplacesAChangedProduct()
    {
        var index = new TestCatalogue().Product("a", names: AllNames("tomato")).Recipe("r", Course.Main, "x", ["a"]).Index();

        index.Apply(
            new CatalogueSnapshot([], [new CatalogueProductRow(P("a"), ProductCategory.Vegetables, false, ProductStatus.Active, AllNames("tomato renamed"))]),
            []);

        index.Current.Products[P("a")].NameIn(Language.En).ShouldBe("tomato renamed");
        index.Current.SearchIn(Language.En).Search("tomato r", null, 5).Count.ShouldBe(1);
    }

    [Fact]
    public void Apply_PublishedBeforeTheFirstLoad_IsIgnored()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        index.Apply(new TestCatalogue().Recipe("r", Course.Main, "x", ["a"]).Snapshot(), [R("r")]);

        index.IsReady.ShouldBeFalse();
        index.Snapshot.ShouldBeNull();
    }

    [Fact]
    public void Apply_NeverChangesAVersionAReaderAlreadyHolds()
    {
        var index = new TestCatalogue().Recipe("old", Course.Main, "x", ["a"]).Index();
        var before = index.Current;

        index.Apply(new TestCatalogue().Recipe("added", Course.Main, "x", ["a"]).Snapshot(), [R("added")]);

        before.Recipes.Select(r => r.Id).ShouldBe([R("old")]);
        index.Current.ShouldNotBeSameAs(before);
        index.Current.Recipes.Count.ShouldBe(2);
    }

    [Fact]
    public void Apply_RestampsTheLoadTime()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var index = new CatalogueIndex(clock);
        index.Load(Empty);
        clock.Now = clock.Now.AddHours(3);

        index.Apply(Empty, []);

        index.Current.LoadedAt.ShouldBe(clock.Now);
    }

    [Fact]
    public void Apply_NullArguments_Throw()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        Should.Throw<ArgumentNullException>(() => index.Apply(null!, []));
        Should.Throw<ArgumentNullException>(() => index.Apply(Empty, null!));
    }
}
