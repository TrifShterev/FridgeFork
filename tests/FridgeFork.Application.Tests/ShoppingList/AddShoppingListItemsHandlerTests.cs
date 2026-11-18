using FluentValidation;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Recipes;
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
/// <see cref="AddShoppingListItemsHandler"/> with fakes for the store and the ingredient reader and a real in-memory
/// catalogue index: who may add, what is rejected with which status, what reaches the store.
/// </summary>
public sealed class AddShoppingListItemsHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// soup: tomato 200 g, salt to taste (a staple), optional basil. pasta: tomato 150 g, flour 300 g, salt, milk 250 ml.
    /// cake: flour twice (200 g, 50 g), milk required 250 ml and again optional (50 ml). ghost: listed in the database
    /// but hidden by an unreviewed English title. mystery is a PendingReview product.
    /// </summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("tomato", ProductCategory.Vegetables)
        .Product("basil", ProductCategory.Vegetables)
        .Product("flour", ProductCategory.Pantry)
        .Product("milk", ProductCategory.DairyAndEggs)
        .Staple("salt")
        .Product("mystery", status: ProductStatus.PendingReview)
        .Recipe("soup", Course.Starter, "bulgarian", ["tomato", "salt"], ["basil"])
        .Recipe("pasta", Course.Main, "italian", ["tomato", "flour", "salt", "milk"])
        .Recipe("cake", Course.Dessert, "french", ["flour", "milk"], ["milk"])
        .Recipe(
            "ghost",
            Course.Main,
            "bulgarian",
            ["tomato"],
            translations: [new(Language.Bg, "ghost", TranslationStatus.Source), new(Language.En, "ghost", TranslationStatus.Draft), new(Language.Fi, "ghost", TranslationStatus.Reviewed)]);

    private static RecipeIngredientLineRow Line(string recipe, string product, int position, Quantity quantity, bool optional = false) =>
        new(R(recipe), P(product), position, quantity, optional);

    private static FakeIngredientReader Lines() => new(
        Line("soup", "tomato", 1, Quantity.Of(200, Unit.Gram)),
        Line("soup", "salt", 2, Quantity.ToTaste),
        Line("soup", "basil", 3, Quantity.Of(3, Unit.Piece), optional: true),
        Line("pasta", "tomato", 1, Quantity.Of(150, Unit.Gram)),
        Line("pasta", "flour", 2, Quantity.Of(300, Unit.Gram)),
        Line("pasta", "salt", 3, Quantity.ToTaste),
        Line("pasta", "milk", 4, Quantity.Of(250, Unit.Millilitre)),
        Line("cake", "flour", 1, Quantity.Of(200, Unit.Gram)),
        Line("cake", "flour", 2, Quantity.Of(50, Unit.Gram)),
        Line("cake", "milk", 3, Quantity.Of(250, Unit.Millilitre)),
        Line("cake", "milk", 5, Quantity.Of(50, Unit.Millilitre), optional: true),
        Line("ghost", "tomato", 1, Quantity.Of(999, Unit.Gram)));

    private sealed record Rig(
        AddShoppingListItemsHandler Handler,
        FakeShoppingListStore Store,
        FakeIngredientReader Reader,
        FakeOwnRecipeCards OwnRecipes,
        FakeUserFridgeStore Fridge);

    private static Rig Build(TestCaller? caller = null, ShoppingListOptions? options = null, FakeIngredientReader? reader = null, CatalogueIndex? index = null)
    {
        var store = new FakeShoppingListStore();
        reader ??= Lines();
        var ownRecipes = new FakeOwnRecipeCards();
        var fridge = new FakeUserFridgeStore();
        var handler = new AddShoppingListItemsHandler(
            store,
            reader,
            ownRecipes,
            fridge,
            index ?? Kitchen().Index(),
            caller ?? TestCaller.At(RoleLevel.User),
            options ?? new ShoppingListOptions());
        return new Rig(handler, store, reader, ownRecipes, fridge);
    }

    private static AddShoppingListItemsRequest Request(string[] recipes, string[] products) =>
        new([.. recipes.Select(R)], [.. products.Select(P)]);

    private static ShoppingListAddition AdditionOf(Rig rig, string product) =>
        rig.Store.AddCalls.ShouldHaveSingleItem().Additions.Single(a => a.ProductId == P(product));

    // ---------------------------------------------------------------- who may add

    [Fact]
    public async Task Guest_IsRefusedWith401_BeforeTheCatalogueOrTheDatabaseAreTouched()
    {
        // An index that was never loaded: reading it would throw CatalogueNotReadyException, not AccessDenied.
        var rig = Build(TestCaller.Guest, index: new CatalogueIndex(TimeProvider.System));

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token));

        ex.IsAuthenticated.ShouldBeFalse();
        rig.Reader.Calls.ShouldBe(0);
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task SignedInWithoutAnyRole_IsRefusedWith403_BeforeTheCatalogueOrTheDatabaseAreTouched()
    {
        var rig = Build(TestCaller.WithoutRoles(), index: new CatalogueIndex(TimeProvider.System));

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token));

        ex.IsAuthenticated.ShouldBeTrue();
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task EveryLevelFromUserUp_MayAdd_AndTheOwnerIsTheCallerNeverARequestValue(RoleLevel level)
    {
        var userId = Guid.NewGuid();
        var rig = Build(TestCaller.At(level, userId));

        await rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().UserId.ShouldBe(userId);
    }

    [Fact]
    public async Task NullRequest_IsAProgrammingError() =>
        await Should.ThrowAsync<ArgumentNullException>(() => Build().Handler.HandleAsync(null!, Token));

    // ---------------------------------------------------------------- 404

    [Fact]
    public async Task UnknownRecipe_Is404_AndNothingIsWritten()
    {
        var rig = Build();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(
            () => rig.Handler.HandleAsync(new AddShoppingListItemsRequest([Guid.NewGuid()], [P("tomato")]), Token));

        ex.Entity.ShouldBe("Recipe");
        rig.Reader.Calls.ShouldBe(0);
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARecipeTheCatalogueDoesNotList_Is404_LikeAnUnknownOne()
    {
        var rig = Build();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(() => rig.Handler.HandleAsync(Request(["ghost"], ["tomato"]), Token));

        ex.Entity.ShouldBe("Recipe");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task OneUnlistedRecipeAmongListedOnes_FailsTheWholeAdd()
    {
        var rig = Build();

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Handler.HandleAsync(Request(["soup", "ghost"], ["tomato"]), Token));

        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownProduct_Is404_ForAManualAddAndForARecipeAdd(bool manual)
    {
        var rig = Build();
        var recipes = manual ? Array.Empty<Guid>() : [R("soup")];

        var ex = await Should.ThrowAsync<EntityNotFoundException>(
            () => rig.Handler.HandleAsync(new AddShoppingListItemsRequest(recipes, [P("tomato"), Guid.NewGuid()]), Token));

        ex.Entity.ShouldBe("Product");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ManualAddOfAPendingReviewProduct_Is404()
    {
        var rig = Build();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(() => rig.Handler.HandleAsync(Request([], ["mystery"]), Token));

        ex.Entity.ShouldBe("Product");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- 400 productIds[i]

    private static async Task<string[]> FailedFieldsAsync(Rig rig, AddShoppingListItemsRequest request)
    {
        var ex = await Should.ThrowAsync<ValidationException>(() => rig.Handler.HandleAsync(request, Token));
        return [.. ex.Errors.Select(e => e.PropertyName)];
    }

    [Fact]
    public async Task AProductNoGivenRecipeRequires_Is400OnItsIndex_AndNothingIsWritten()
    {
        var rig = Build();

        // soup has no flour.
        var fields = await FailedFieldsAsync(rig, Request(["soup"], ["tomato", "flour"]));

        fields.ShouldBe(["productIds[1]"]);
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AProductThatIsOnlyOptional_IsAccepted_BecauseEveryLineKindCounts()
    {
        var rig = Build();

        // basil is soup's optional garnish: chosen mode accepts required, optional and pantry lines alike.
        await rig.Handler.HandleAsync(Request(["soup"], ["basil", "tomato"]), Token);

        AdditionOf(rig, "basil").Lines.ShouldBe([new ShoppingListSourceLine(R("soup"), 3, Quantity.Of(3, Unit.Piece))]);
    }

    [Fact]
    public async Task EveryOffendingProduct_IsReported_NotJustTheFirst()
    {
        var rig = Build();

        // flour and milk are not soup's ingredients; tomato and basil are.
        var fields = await FailedFieldsAsync(rig, Request(["soup"], ["flour", "tomato", "basil", "milk"]));

        fields.ShouldBe(["productIds[0]", "productIds[3]"]);
    }

    [Fact]
    public async Task AProductFromAnotherRecipeThanTheGivenOnes_Is400()
    {
        var rig = Build();

        // pasta needs milk, but only the soup is named.
        (await FailedFieldsAsync(rig, Request(["soup"], ["milk"]))).ShouldBe(["productIds[0]"]);
    }

    [Fact]
    public async Task AProductThatIsRequiredInOneRecipeAndOptionalInAnother_IsAccepted()
    {
        var reader = new FakeIngredientReader(
            Line("soup", "basil", 3, Quantity.Of(3, Unit.Piece), optional: true),
            Line("pasta", "basil", 5, Quantity.Of(1, Unit.Bunch)));
        var rig = Build(reader: reader);

        await rig.Handler.HandleAsync(Request(["soup", "pasta"], ["basil"]), Token);

        // Every line of the given recipes that names the product goes on the list, optional or not.
        AdditionOf(rig, "basil").Lines.ShouldBe(
        [
            new ShoppingListSourceLine(R("pasta"), 5, Quantity.Of(1, Unit.Bunch)),
            new ShoppingListSourceLine(R("soup"), 3, Quantity.Of(3, Unit.Piece)),
        ], ignoreOrder: true);
    }

    // ---------------------------------------------------------------- what reaches the store

    [Fact]
    public async Task PantryStaples_AreAccepted_WithTheirToTasteLine()
    {
        var rig = Build();

        await rig.Handler.HandleAsync(Request(["soup"], ["salt"]), Token);

        var salt = AdditionOf(rig, "salt");
        salt.IsManual.ShouldBeFalse();
        salt.Lines.ShouldBe([new ShoppingListSourceLine(R("soup"), 2, Quantity.ToTaste)]);
    }

    [Fact]
    public async Task BothLinesOfAProductInOneRecipe_AreKept_RequiredAndOptional()
    {
        var rig = Build();

        await rig.Handler.HandleAsync(Request(["cake"], ["milk"]), Token);

        // cake lists milk as required (position 3) and again as optional (position 5); missing mode and chosen mode
        // both use every line kind, so the list holds both.
        AdditionOf(rig, "milk").Lines.ShouldBe(
        [
            new ShoppingListSourceLine(R("cake"), 3, Quantity.Of(250, Unit.Millilitre)),
            new ShoppingListSourceLine(R("cake"), 5, Quantity.Of(50, Unit.Millilitre)),
        ], ignoreOrder: true);
    }

    [Fact]
    public async Task ARecipeThatListsAProductTwice_ContributesBothLines()
    {
        var rig = Build();

        await rig.Handler.HandleAsync(Request(["cake"], ["flour"]), Token);

        AdditionOf(rig, "flour").Lines.OrderBy(l => l.Position).ShouldBe(
        [
            new ShoppingListSourceLine(R("cake"), 1, Quantity.Of(200, Unit.Gram)),
            new ShoppingListSourceLine(R("cake"), 2, Quantity.Of(50, Unit.Gram)),
        ]);
    }

    [Fact]
    public async Task LinesComeFromEveryGivenRecipe_AndFromNoOther()
    {
        var rig = Build();

        await rig.Handler.HandleAsync(Request(["soup", "pasta"], ["tomato", "flour"]), Token);

        // ghost also lists tomato, but it was not asked for; cake lists flour, likewise.
        AdditionOf(rig, "tomato").Lines.Select(l => (l.RecipeId, l.Position)).ShouldBe([(R("soup"), 1), (R("pasta"), 1)], ignoreOrder: true);
        AdditionOf(rig, "flour").Lines.Select(l => (l.RecipeId, l.Position)).ShouldBe([(R("pasta"), 2)]);
    }

    [Fact]
    public async Task ARowOfAnotherRecipeOrProduct_FromTheReader_IsIgnored_TheHandlerFiltersToo()
    {
        var reader = Lines();
        reader.ReturnEverything = true;
        var rig = Build(reader: reader);

        await rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().Additions.ShouldHaveSingleItem()
            .Lines.ShouldBe([new ShoppingListSourceLine(R("soup"), 1, Quantity.Of(200, Unit.Gram))]);
    }

    [Fact]
    public async Task TheReaderIsAskedOnce_WithExactlyTheGivenRecipesAndProducts()
    {
        var rig = Build();

        await rig.Handler.HandleAsync(Request(["soup", "pasta"], ["tomato", "salt"]), Token);

        rig.Reader.Calls.ShouldBe(1);
        rig.Reader.LastRecipeIds.ShouldBe([R("soup"), R("pasta")], ignoreOrder: true);
        rig.Reader.LastProductIds.ShouldBe([P("tomato"), P("salt")], ignoreOrder: true);
    }

    [Fact]
    public async Task IsManual_IsSetOnlyWhenThereAreNoRecipeIds()
    {
        var manual = Build();
        await manual.Handler.HandleAsync(Request([], ["tomato", "flour"]), Token);

        var fromRecipe = Build();
        await fromRecipe.Handler.HandleAsync(Request(["pasta"], ["tomato", "flour"]), Token);

        var manualAdditions = manual.Store.AddCalls.ShouldHaveSingleItem().Additions;
        manualAdditions.ShouldAllBe(a => a.IsManual && a.Lines.Count == 0);
        manualAdditions.Select(a => a.ProductId).ShouldBe([P("tomato"), P("flour")]);
        manual.Reader.Calls.ShouldBe(0);

        fromRecipe.Store.AddCalls.ShouldHaveSingleItem().Additions.ShouldAllBe(a => !a.IsManual && a.Lines.Count > 0);
    }

    [Fact]
    public async Task ADuplicateProductId_ReachesTheStoreOnce_ThePortRequiresDistinctProducts()
    {
        var rig = Build();
        var request = new AddShoppingListItemsRequest([R("soup")], [P("tomato"), P("tomato")]);

        await rig.Handler.HandleAsync(request, Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().Additions.Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- the cap and the answer

    [Theory]
    [InlineData(200, 200)]
    [InlineData(3, 3)]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    public async Task TheConfiguredCap_IsPassedToTheStore_AndEchoedInTheAnswer(int maxItems, int expectedLimit)
    {
        var rig = Build(options: new ShoppingListOptions { MaxItems = maxItems });

        var response = await rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().Limit.ShouldBe(expectedLimit);
        response.Limit.ShouldBe(expectedLimit);
    }

    [Fact]
    public void TheDefaultCap_Is200()
    {
        ShoppingListOptions.DefaultMaxItems.ShouldBe(200);
        new ShoppingListOptions().MaxItems.ShouldBe(200);
        ShoppingListOptions.SectionName.ShouldBe("ShoppingList");
    }

    [Fact]
    public async Task LimitReached_IsA409StateConflict_WithTheShoppingListFullCode()
    {
        var rig = Build(options: new ShoppingListOptions { MaxItems = 3 });
        rig.Store.AddOutcome = new AddShoppingListOutcome(LimitReached: true, 0, 0, 0, TotalCount: 3);

        var ex = await Should.ThrowAsync<StateConflictException>(() => rig.Handler.HandleAsync(Request(["soup"], ["tomato"]), Token));

        ex.Code.ShouldBe("shopping-list-full");
        ex.Code.ShouldBe(ShoppingListProblemCodes.ShoppingListFull);
    }

    [Fact]
    public async Task TheOutcome_MapsOntoTheResponse_UnchangedBecomesAlreadyOnList()
    {
        var rig = Build(options: new ShoppingListOptions { MaxItems = 50 });
        rig.Store.AddOutcome = new AddShoppingListOutcome(LimitReached: false, Added: 1, Updated: 2, Unchanged: 3, TotalCount: 7);

        var response = await rig.Handler.HandleAsync(Request(["pasta"], ["tomato", "flour", "milk"]), Token);

        response.ShouldBe(new AddShoppingListItemsResponse(Added: 1, Updated: 2, AlreadyOnList: 3, TotalCount: 7, Limit: 50, InFridgeCount: 0, PartlyInFridgeCount: 0));
    }
}
