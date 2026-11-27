using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The fridge snapshot of a list item (<c>ShoppingListItem.FridgeQuantity</c>) through <see cref="IShoppingListStore"/>
/// against SQL Server: set by a new item, set on an existing item only when a new recipe line is inserted, never
/// overwritten or cleared by an add, not counted in the outcome, returned by <c>ListAsync</c>, and gone with the item.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListSnapshotStoreTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private const int Limit = 50;

    private Guid _user;

    private async Task StartWithUserAsync()
    {
        await StartShoppingAsync();
        _user = (await App.CreateUserAsync()).Id;
    }

    private async Task<T> WithStoreAsync<T>(Func<IShoppingListStore, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IShoppingListStore>());
    }

    private static ShoppingListAddition FromRecipe(Guid productId, Guid recipeId, int position, Quantity quantity, Quantity? snapshot = null) =>
        new(productId, IsManual: false, [new ShoppingListSourceLine(recipeId, position, quantity)]) { FridgeQuantity = snapshot };

    private Task<AddShoppingListOutcome> AddAsync(params ShoppingListAddition[] additions) =>
        WithStoreAsync(store => store.AddAsync(_user, additions, Limit, null, Token));

    private Task<IReadOnlyList<ShoppingListItemRecord>> ListAsync() => WithStoreAsync(store => store.ListAsync(_user, Token));

    private async Task<ShoppingListItemRecord> ItemAsync(Guid productId) =>
        (await ListAsync()).Single(item => item.ProductId == productId);

    private static readonly Quantity Piece1 = Quantity.Of(1, Unit.Piece);

    private static readonly Quantity Piece2 = Quantity.Of(2, Unit.Piece);

    private static readonly Quantity Piece5 = Quantity.Of(5, Unit.Piece);

    [Fact]
    public async Task ANewItem_StoresTheSnapshot_AndListingReturnsIt()
    {
        await StartWithUserAsync();

        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1));

        var item = await ItemAsync(ShoppingSeed.Egg);
        item.FridgeQuantity.ShouldBe(Piece1);
        item.Lines.ShouldBe([new ShoppingListSourceLine(ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece))]);
    }

    [Fact]
    public async Task ANewItem_WithoutASnapshot_HasNone()
    {
        await StartWithUserAsync();

        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece)));

        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBeNull();
    }

    [Fact]
    public async Task AnExistingItemWithoutASnapshot_TakesOneOnlyWhenANewRecipeLineIsInserted()
    {
        await StartWithUserAsync();
        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Stew, 2, Piece1));

        var outcome = await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1));

        outcome.Updated.ShouldBe(1, "a new source line counts as an update");
        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBe(Piece1);
    }

    [Fact]
    public async Task AnExistingItemWithoutASnapshot_KeepsNoneWhenTheAddOnlyRepeatsAKnownRecipe()
    {
        await StartWithUserAsync();
        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece)));

        var outcome = await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1));

        outcome.Unchanged.ShouldBe(1);
        outcome.Updated.ShouldBe(0);
        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBeNull("no line was inserted, so the fridge is not subtracted");
    }

    [Fact]
    public async Task AnExistingSnapshot_IsNeverOverwrittenOrCleared_ByLaterAdds()
    {
        await StartWithUserAsync();
        await AddAsync(FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram), snapshot: Quantity.Of(50, Unit.Gram)));

        // A new recipe line with no snapshot, then one with a different snapshot: neither changes the stored one.
        await AddAsync(FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Pasta, 1, Quantity.Of(150, Unit.Gram)));
        await AddAsync(FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Stew, 1, Quantity.Of(2, Unit.Tablespoon), snapshot: Quantity.Of(9, Unit.Gram)));

        (await ItemAsync(ShoppingSeed.Tomato)).FridgeQuantity.ShouldBe(Quantity.Of(50, Unit.Gram));
    }

    [Fact]
    public async Task TheSnapshot_DoesNotChangeTheOutcomeCounts()
    {
        await StartWithUserAsync();

        var fresh = await AddAsync(
            FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1),
            FromRecipe(ShoppingSeed.Flour, ShoppingSeed.Cake, 1, Quantity.Of(200, Unit.Gram)));

        fresh.Added.ShouldBe(2);
        fresh.Updated.ShouldBe(0);
        fresh.Unchanged.ShouldBe(0);
        fresh.TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task RemovingTheItem_DropsItsSnapshot_AndAReAddStartsClean()
    {
        await StartWithUserAsync();
        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1));

        await WithStoreAsync(store => store.RemoveAsync(_user, ShoppingSeed.Egg, Token));
        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece2));

        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBe(Piece2, "the old snapshot went with the item");
    }

    [Fact]
    public async Task ClearingTheList_DropsEverySnapshot()
    {
        await StartWithUserAsync();
        await AddAsync(
            FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1),
            FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram), snapshot: Quantity.Of(50, Unit.Gram)));

        await WithStoreAsync(store => store.ClearAsync(_user, Token));
        await AddAsync(FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece)));

        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBeNull();
    }

    [Fact]
    public async Task ASnapshotIsPerItem_NotShared_WithAnotherProductOfTheSameRecipe()
    {
        await StartWithUserAsync();

        await AddAsync(
            FromRecipe(ShoppingSeed.Egg, ShoppingSeed.Cake, 3, Quantity.Of(3, Unit.Piece), snapshot: Piece1),
            FromRecipe(ShoppingSeed.Milk, ShoppingSeed.Cake, 4, Quantity.Of(0.4m, Unit.Litre)));

        (await ItemAsync(ShoppingSeed.Milk)).FridgeQuantity.ShouldBeNull();
        (await ItemAsync(ShoppingSeed.Egg)).FridgeQuantity.ShouldBe(Piece1);
    }
}
