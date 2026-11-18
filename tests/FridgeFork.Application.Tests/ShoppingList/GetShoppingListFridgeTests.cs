using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Tests.MyFridge;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// <see cref="GetShoppingListHandler"/> with the fridge snapshot: the total is the scaled sum minus the snapshot (clamped
/// at 0), the sources keep the full need, servings changes rescale the sources and the total, and the caller's own
/// approved recipes (Private included) resolve their titles while another user's private recipe reads as no longer listed.
/// </summary>
public sealed class GetShoppingListFridgeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Monday = new(2026, 11, 2, 8, 0, 0, DateTimeKind.Unspecified);

    /// <summary>bread (base 4, banana 4 pcs and flour 300 g), loaf (base 4, banana 2 pcs), roll (banana 2 pcs).</summary>
    private static TestCatalogue Kitchen() => new TestCatalogue()
        .Product("banana", ProductCategory.Vegetables, names: AllNames("Банан", "Banana", "Banaani"))
        .Product("flour", ProductCategory.Pantry, names: AllNames("Брашно", "Flour", "Jauho"))
        .Recipe("bread", Course.Main, "bulgarian", ["banana", "flour"], slug: "banana-bread",
            translations:
            [
                new(Language.Bg, "Банан хляб", TranslationStatus.Source),
                new(Language.En, "Banana bread", TranslationStatus.Reviewed),
                new(Language.Fi, "Banaanileipä", TranslationStatus.Reviewed),
            ])
        .Recipe("loaf", Course.Main, "bulgarian", ["banana"], slug: "loaf")
        .Recipe("roll", Course.Starter, "bulgarian", ["banana"], slug: "roll");

    private static ShoppingListSourceLine Source(string recipe, int position, Quantity quantity) => new(R(recipe), position, quantity);

    private static ShoppingListItemRecord Banana(params ShoppingListSourceLine[] lines) =>
        new(P("banana"), false, false, Monday, lines) { FridgeQuantity = null };

    private static ShoppingListItemRecord WithSnapshot(ShoppingListItemRecord record, Quantity snapshot) =>
        record with { FridgeQuantity = snapshot };

    private static async Task<ShoppingListItemDto> BananaOf(
        FakeShoppingListStore store,
        FakeOwnRecipeCards? own = null,
        TestCaller? caller = null)
    {
        var handler = new GetShoppingListHandler(store, Kitchen().Index(), own ?? new FakeOwnRecipeCards(), caller ?? TestCaller.At(RoleLevel.User), new ShoppingListOptions());
        var response = await handler.HandleAsync(Language.En, Token);
        return response.Items.Single(i => i.ProductId == P("banana"));
    }

    // ---------------------------------------------------------------- the total with a snapshot

    [Fact]
    public async Task ThreeNeededFromTwoRecipes_OneInTheFridge_ReadsTwoToBuy_WithTheSourcesAtTheirFullNeed()
    {
        // 2 + 2 needed (loaf and roll), 1 in the fridge at the add: the list reads 3.
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(Banana(Source("loaf", 1, Quantity.Of(2, Unit.Piece)), Source("roll", 1, Quantity.Of(2, Unit.Piece))), Quantity.Of(1, Unit.Piece)) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 3));
        banana.InFridge.ShouldBe(new QuantityDto(Unit.Piece, 1));
        banana.Sources.Single(s => s.RecipeId == R("loaf")).Quantities.ShouldBe([new QuantityDto(Unit.Piece, 2)]);
        banana.Sources.Single(s => s.RecipeId == R("roll")).Quantities.ShouldBe([new QuantityDto(Unit.Piece, 2)]);
    }

    [Fact]
    public async Task WithoutASnapshot_TheTotalIsTheWholeNeed_AndInFridgeIsNull()
    {
        var store = new FakeShoppingListStore
        {
            Records = { Banana(Source("bread", 1, Quantity.Of(4, Unit.Piece))) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 4));
        banana.InFridge.ShouldBeNull();
    }

    [Fact]
    public async Task TheSnapshotLargerThanTheNeed_ClampsTheTotalAtZero()
    {
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(Banana(Source("loaf", 1, Quantity.Of(2, Unit.Piece))), Quantity.Of(9, Unit.Piece)) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 0));
        banana.InFridge.ShouldBe(new QuantityDto(Unit.Piece, 9));
    }

    [Fact]
    public async Task ASnapshotInAnotherUnitFamily_IsNotSubtracted_TheTotalStaysAsItWas()
    {
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(new ShoppingListItemRecord(P("flour"), false, false, Monday, [Source("bread", 2, Quantity.Of(300, Unit.Gram))]), Quantity.Of(2, Unit.Piece)) },
        };

        var handler = new GetShoppingListHandler(store, Kitchen().Index(), new FakeOwnRecipeCards(), TestCaller.At(RoleLevel.User), new ShoppingListOptions());
        var flour = (await handler.HandleAsync(Language.En, Token)).Items.Single();

        flour.Total.ShouldBe(new QuantityDto(Unit.Gram, 300));
        flour.InFridge.ShouldBe(new QuantityDto(Unit.Piece, 2));
    }

    // ---------------------------------------------------------------- servings

    [Fact]
    public async Task LoweringTheServingsToTheSnapshot_ReadsZero_NotNegative()
    {
        // bread: 4 pcs at base 4; at 2 servings it is 2 pcs. The fridge snapshot is 2 → covered now.
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(Banana(Source("bread", 1, Quantity.Of(4, Unit.Piece))), Quantity.Of(2, Unit.Piece)) },
            RecipeServingRows = { (R("bread"), 2, 4) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 0));
        banana.Sources.Single().Servings.ShouldBe(2);
        banana.Sources.Single().Quantities.ShouldBe([new QuantityDto(Unit.Piece, 2)]);
    }

    [Fact]
    public async Task RaisingTheServings_RescalesTheNeed_AndKeepsTheSnapshotFixed()
    {
        // bread at 8 servings needs 8 pcs; the snapshot stays at 1 → 7 to buy.
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(Banana(Source("bread", 1, Quantity.Of(4, Unit.Piece))), Quantity.Of(1, Unit.Piece)) },
            RecipeServingRows = { (R("bread"), 8, 4) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 7));
        banana.InFridge.ShouldBe(new QuantityDto(Unit.Piece, 1));
    }

    // ---------------------------------------------------------------- sources and their titles

    [Fact]
    public async Task IndexedSources_ResolveTheirSlugAndTitle_WithoutAnyOwnQuery()
    {
        var own = new FakeOwnRecipeCards();
        var store = new FakeShoppingListStore
        {
            Records = { Banana(Source("bread", 1, Quantity.Of(4, Unit.Piece))) },
        };

        var banana = await BananaOf(store, own);

        banana.Sources.Single().Slug.ShouldBe("banana-bread");
        banana.Sources.Single().Title.ShouldBe("Banana bread");
        own.Calls.ShouldBe(0, "only sources the index does not hold are read from the database");
    }

    [Fact]
    public async Task TheCallersOwnPrivateRecipe_ResolvesItsTitleAndSlug()
    {
        var privateId = Guid.Parse("77777777-7777-7777-7777-777777777777");
        var own = new FakeOwnRecipeCards();
        own.Cards.Add((TestCaller.DefaultUserId, new OwnRecipeCard(
            privateId,
            "my-soup",
            Visibility.Private,
            Course.Main,
            null,
            20,
            Difficulty.Easy,
            4,
            null,
            1,
            [new OwnRecipeTitle(Language.En, "My soup", TranslationStatus.Machine)])));
        var store = new FakeShoppingListStore
        {
            Records = { new ShoppingListItemRecord(P("banana"), false, false, Monday, [new ShoppingListSourceLine(privateId, 1, Quantity.Of(2, Unit.Piece))]) },
        };

        var banana = await BananaOf(store, own);

        own.Calls.ShouldBe(1);
        banana.Sources.Single().RecipeId.ShouldBe(privateId);
        banana.Sources.Single().Slug.ShouldBe("my-soup");
        banana.Sources.Single().Title.ShouldBe("My soup");
        banana.Sources.Single().Quantities.ShouldBe([new QuantityDto(Unit.Piece, 2)]);
    }

    [Fact]
    public async Task AnotherUsersPrivateRecipe_ReadsAsNoLongerListed_WithoutSlugOrTitle()
    {
        var foreignId = Guid.Parse("88888888-8888-8888-8888-888888888888");
        var own = new FakeOwnRecipeCards();
        own.Cards.Add((Guid.Parse("99999999-9999-9999-9999-999999999999"), new OwnRecipeCard(
            foreignId,
            "their-soup",
            Visibility.Private,
            Course.Main,
            null,
            20,
            Difficulty.Easy,
            4,
            null,
            1,
            [new OwnRecipeTitle(Language.En, "Their soup", TranslationStatus.Machine)])));
        var store = new FakeShoppingListStore
        {
            Records = { new ShoppingListItemRecord(P("banana"), false, false, Monday, [new ShoppingListSourceLine(foreignId, 1, Quantity.Of(2, Unit.Piece))]) },
        };

        var banana = await BananaOf(store, own);

        var source = banana.Sources.Single();
        source.RecipeId.ShouldBe(foreignId);
        source.Slug.ShouldBeNull();
        source.Title.ShouldBeNull();
        source.Quantities.ShouldBe([new QuantityDto(Unit.Piece, 2)], "the need still shows");
    }

    [Fact]
    public async Task AnOwnRecipeMovedBackToPending_ReadsAsNoLongerListed()
    {
        // The reader returns nothing for a recipe that is no longer approved.
        var pendingId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        var store = new FakeShoppingListStore
        {
            Records = { new ShoppingListItemRecord(P("banana"), false, false, Monday, [new ShoppingListSourceLine(pendingId, 1, Quantity.Of(2, Unit.Piece))]) },
        };

        var banana = await BananaOf(store, new FakeOwnRecipeCards());

        banana.Sources.Single().Slug.ShouldBeNull();
        banana.Sources.Single().Title.ShouldBeNull();
    }

    // ---------------------------------------------------------------- the snapshot is never in the sources

    [Fact]
    public async Task TheSourcesCarryTheFullNeed_TheSnapshotIsOnlyInTheTotal()
    {
        var store = new FakeShoppingListStore
        {
            Records = { WithSnapshot(Banana(Source("bread", 1, Quantity.Of(4, Unit.Piece))), Quantity.Of(3, Unit.Piece)) },
        };

        var banana = await BananaOf(store);

        banana.Total.ShouldBe(new QuantityDto(Unit.Piece, 1));
        banana.Sources.Single().Quantities.ShouldBe([new QuantityDto(Unit.Piece, 4)]);
    }
}
