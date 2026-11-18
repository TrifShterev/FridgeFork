using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// <see cref="GetShoppingListHandler"/>: the list rows come from the (fake) store, names, titles and slugs from the
/// in-memory catalogue index, amounts from <see cref="ShoppingQuantities"/>.
/// </summary>
public sealed class GetShoppingListHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Monday = new(2026, 11, 2, 8, 0, 0, DateTimeKind.Unspecified);

    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("milk", ProductCategory.DairyAndEggs, names: AllNames("Мляко", "Milk", "Maito"))
        .Product("tomato", ProductCategory.Vegetables, names: AllNames("Домат", "Tomato", "Tomaatti"))
        .Staple("salt")
        // English name is an unreviewed draft: it is not shown, the Bulgarian name is.
        .Product("mystery", ProductCategory.Pantry, names:
        [
            Name(Language.Bg, "Мистерия", TranslationStatus.Source),
            Name(Language.En, "Mystery draft", TranslationStatus.Draft),
            Name(Language.Fi, "Mysteeri"),
        ])
        .Recipe("r1", Course.Main, "bulgarian", ["tomato", "milk"], slug: "apple-soup",
            translations:
            [
                new(Language.Bg, "Ябълкова супа", TranslationStatus.Source),
                new(Language.En, "Apple soup", TranslationStatus.Reviewed),
                new(Language.Fi, "Tomaattikeitto", TranslationStatus.Reviewed),
            ])
        .Recipe("r2", Course.Main, "bulgarian", ["tomato", "milk"], slug: "banana-bread",
            translations:
            [
                new(Language.Bg, "Банан хляб", TranslationStatus.Source),
                new(Language.En, "Banana bread", TranslationStatus.Reviewed),
                new(Language.Fi, "Appelsiinikakku", TranslationStatus.Reviewed),
            ]);

    private static ShoppingListSourceLine Source(string recipe, int position, Quantity quantity) => new(R(recipe), position, quantity);

    private static ShoppingListItemRecord Item(
        string product,
        IEnumerable<ShoppingListSourceLine>? lines = null,
        bool isChecked = false,
        bool isManual = false,
        DateTime? addedAt = null) =>
        new(P(product), isManual, isChecked, addedAt ?? Monday, [.. lines ?? []]);

    private static async Task<ShoppingListResponse> GetAsync(
        FakeShoppingListStore store,
        Language language = Language.En,
        TestCaller? caller = null,
        ShoppingListOptions? options = null,
        CatalogueIndex? index = null)
    {
        var handler = new GetShoppingListHandler(store, index ?? Kitchen().Index(), new FakeOwnRecipeCards(), caller ?? TestCaller.At(RoleLevel.User), options ?? new ShoppingListOptions());
        return await handler.HandleAsync(language, Token);
    }

    // ---------------------------------------------------------------- access

    [Fact]
    public async Task Guest_Gets401_BeforeTheCatalogueOrTheStoreAreTouched()
    {
        var store = new FakeShoppingListStore();

        var ex = await Should.ThrowAsync<AccessDeniedException>(
            () => GetAsync(store, caller: TestCaller.Guest, index: new CatalogueIndex(TimeProvider.System)));

        ex.IsAuthenticated.ShouldBeFalse();
        store.ListCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADowngradedAccountWithoutAnyRole_StillSeesItsList()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore { Records = { Item("milk") } };

        var response = await GetAsync(store, caller: new TestCaller(userId, []));

        response.Items.Count.ShouldBe(1);
        store.ListCalls.ShouldBe([userId]);
    }

    [Fact]
    public async Task TheStoreIsReadForTheCaller_NeverForAnotherUser()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore();

        await GetAsync(store, caller: TestCaller.At(RoleLevel.Pro, userId));

        store.ListCalls.ShouldBe([userId]);
    }

    // ---------------------------------------------------------------- shape and counts

    [Fact]
    public async Task AnEmptyList_IsEmpty_AndStillReportsTheCap()
    {
        var response = await GetAsync(new FakeShoppingListStore(), options: new ShoppingListOptions { MaxItems = 7 });

        response.Items.ShouldBeEmpty();
        response.TotalCount.ShouldBe(0);
        response.CheckedCount.ShouldBe(0);
        response.Limit.ShouldBe(7);
    }

    [Fact]
    public async Task Counts_CoverTheItemsShown_AndTheCheckedOnes()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("milk", isChecked: true), Item("tomato"), Item("salt", isChecked: true) },
        };

        var response = await GetAsync(store, options: new ShoppingListOptions { MaxItems = 3 });

        response.TotalCount.ShouldBe(3);
        response.CheckedCount.ShouldBe(2);
        response.Limit.ShouldBe(3);
        response.Items.Count.ShouldBe(3);
    }

    [Fact]
    public async Task AnItemWhoseProductTheIndexDoesNotKnow_IsSkipped_AndNotCounted()
    {
        var store = new FakeShoppingListStore
        {
            Records =
            {
                Item("milk", isChecked: true),
                new ShoppingListItemRecord(Guid.NewGuid(), false, true, Monday, []),
            },
        };

        var response = await GetAsync(store);

        response.Items.Select(i => i.ProductId).ShouldBe([P("milk")]);
        response.TotalCount.ShouldBe(1);
        response.CheckedCount.ShouldBe(1);
    }

    [Fact]
    public async Task EachItem_CarriesItsFlags_Category_AndAUtcAddedAt()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("salt", isChecked: true, isManual: true, addedAt: Monday) },
        };

        var item = (await GetAsync(store)).Items.ShouldHaveSingleItem();

        item.ProductId.ShouldBe(P("salt"));
        item.Category.ShouldBe(ProductCategory.Pantry);
        item.IsPantryStaple.ShouldBeTrue();
        item.IsChecked.ShouldBeTrue();
        item.IsManual.ShouldBeTrue();
        item.AddedAt.ShouldBe(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero));
        item.AddedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    // ---------------------------------------------------------------- order

    [Fact]
    public async Task Items_AreOldestFirst_ThenByProductId()
    {
        var store = new FakeShoppingListStore
        {
            Records =
            {
                Item("tomato", addedAt: Monday.AddHours(3)),
                Item("milk", addedAt: Monday),
                Item("salt", addedAt: Monday),
            },
        };

        var response = await GetAsync(store);

        var firstTwo = new[] { P("milk"), P("salt") }.Order().ToArray();
        response.Items.Select(i => i.ProductId).ShouldBe([.. firstTwo, P("tomato")]);
    }

    [Fact]
    public async Task Sources_AreOrderedByTitleInTheRequestLanguage()
    {
        var lines = new[] { Source("r1", 1, Quantity.Of(1, Unit.Piece)), Source("r2", 1, Quantity.Of(2, Unit.Piece)) };
        var store = new FakeShoppingListStore { Records = { Item("tomato", lines) } };

        var english = (await GetAsync(store, Language.En)).Items.Single().Sources.Select(s => s.Title);
        var finnish = (await GetAsync(store, Language.Fi)).Items.Single().Sources.Select(s => s.Title);

        // English: Apple soup < Banana bread. Finnish: Appelsiinikakku (r2) < Tomaattikeitto (r1).
        english.ShouldBe(["Apple soup", "Banana bread"]);
        finnish.ShouldBe(["Appelsiinikakku", "Tomaattikeitto"]);
    }

    [Fact]
    public async Task Sources_OfRecipesNoLongerListed_ComeLast_WithoutSlugOrTitle_ButKeepTheirAmounts()
    {
        var gone = Guid.NewGuid();
        var lines = new[]
        {
            new ShoppingListSourceLine(gone, 1, Quantity.Of(40, Unit.Gram)),
            Source("r2", 1, Quantity.Of(2, Unit.Piece)),
            Source("r1", 1, Quantity.Of(1, Unit.Piece)),
        };
        var store = new FakeShoppingListStore { Records = { Item("tomato", lines) } };

        var sources = (await GetAsync(store)).Items.Single().Sources;

        sources.Select(s => s.Title).ShouldBe(["Apple soup", "Banana bread", null]);
        var last = sources.Last();
        last.RecipeId.ShouldBe(gone);
        last.Slug.ShouldBeNull();
        last.Title.ShouldBeNull();
        last.Quantities.ShouldBe([new QuantityDto(Unit.Gram, 40m)]);
    }

    [Fact]
    public async Task Sources_OfListedRecipes_CarryTheSlugAndTheLocalizedTitle()
    {
        var store = new FakeShoppingListStore { Records = { Item("tomato", [Source("r1", 1, Quantity.Of(1, Unit.Piece))]) } };

        var source = (await GetAsync(store, Language.Bg)).Items.Single().Sources.ShouldHaveSingleItem();

        source.RecipeId.ShouldBe(R("r1"));
        source.Slug.ShouldBe("apple-soup");
        source.Title.ShouldBe("Ябълкова супа");
    }

    // ---------------------------------------------------------------- names

    [Theory]
    [InlineData(Language.Bg, "Мляко")]
    [InlineData(Language.En, "Milk")]
    [InlineData(Language.Fi, "Maito")]
    public async Task ProductNames_AreInTheRequestLanguage(Language language, string expected)
    {
        var store = new FakeShoppingListStore { Records = { Item("milk") } };

        (await GetAsync(store, language)).Items.Single().Name.ShouldBe(expected);
    }

    [Theory]
    [InlineData(Language.En, "Мистерия")]
    [InlineData(Language.Bg, "Мистерия")]
    [InlineData(Language.Fi, "Mysteeri")]
    public async Task AProductNameThatIsNotShownInTheLanguage_FallsBackToTheBulgarianName(Language language, string expected)
    {
        var store = new FakeShoppingListStore { Records = { Item("mystery") } };

        (await GetAsync(store, language)).Items.Single().Name.ShouldBe(expected);
    }

    // ---------------------------------------------------------------- amounts

    [Fact]
    public async Task Total_SumsEverySourceLine_AndEachSourceKeepsItsOwnAmount()
    {
        var store = new FakeShoppingListStore
        {
            Records =
            {
                Item("tomato", [Source("r1", 1, Quantity.Of(200, Unit.Gram)), Source("r2", 1, Quantity.Of(150, Unit.Gram))]),
            },
        };

        var item = (await GetAsync(store)).Items.Single();

        item.Total.ShouldBe(new QuantityDto(Unit.Gram, 350m));
        item.Sources.Select(s => (s.Title, s.Quantities.Single().Amount)).ShouldBe([("Apple soup", (decimal?)200m), ("Banana bread", 150m)]);
    }

    [Fact]
    public async Task Total_SumsTwoLinesOfOneRecipe_IntoOneSourceAmount()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("tomato", [Source("r1", 1, Quantity.Of(200, Unit.Gram)), Source("r1", 2, Quantity.Of(50, Unit.Gram))]) },
        };

        var item = (await GetAsync(store)).Items.Single();

        item.Sources.ShouldHaveSingleItem().Quantities.ShouldBe([new QuantityDto(Unit.Gram, 250m)]);
        item.Total.ShouldBe(new QuantityDto(Unit.Gram, 250m));
    }

    [Fact]
    public async Task Total_ConvertsGramsAndKilograms_AndShowsKilogramsFromAThousand()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("tomato", [Source("r1", 1, Quantity.Of(500, Unit.Gram)), Source("r2", 1, Quantity.Of(0.75m, Unit.Kilogram))]) },
        };

        (await GetAsync(store)).Items.Single().Total.ShouldBe(new QuantityDto(Unit.Kilogram, 1.25m));
    }

    [Fact]
    public async Task Total_IsNull_WhenUnitsCannotBeAdded_AndTheSourcesListEachAmount()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("tomato", [Source("r1", 1, Quantity.Of(200, Unit.Gram)), Source("r2", 1, Quantity.Of(2, Unit.Tablespoon))]) },
        };

        var item = (await GetAsync(store)).Items.Single();

        item.Total.ShouldBeNull();
        item.Sources.SelectMany(s => s.Quantities).Select(q => q.Unit).ShouldBe([Unit.Gram, Unit.Tablespoon]);
    }

    [Fact]
    public async Task Total_IsNull_ForToTasteAndForAnItemAddedByHand()
    {
        var store = new FakeShoppingListStore
        {
            Records =
            {
                Item("salt", [Source("r1", 1, Quantity.ToTaste)]),
                Item("milk", isManual: true),
            },
        };

        var items = (await GetAsync(store)).Items;

        items.ShouldAllBe(i => i.Total == null);
        items.Single(i => i.ProductId == P("salt")).Sources.ShouldHaveSingleItem().Quantities.ShouldBeEmpty();
        items.Single(i => i.ProductId == P("milk")).Sources.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARangeIsKept_AsARange()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Item("tomato", [Source("r1", 1, Quantity.Range(2, 3, Unit.Tablespoon)), Source("r2", 1, Quantity.Of(1, Unit.Tablespoon))]) },
        };

        (await GetAsync(store)).Items.Single().Total.ShouldBe(new QuantityDto(Unit.Tablespoon, 3m, 4m));
    }
}
