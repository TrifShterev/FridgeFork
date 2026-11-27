using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// <see cref="IShoppingListStore"/> against SQL Server, called directly (the handlers are covered through the API in the
/// other classes): the contract of the port's XML docs, one statement at a time.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ShoppingListStoreTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private Guid _user;
    private Guid _other;

    private async Task StartWithUsersAsync()
    {
        await StartShoppingAsync();
        _user = (await App.CreateUserAsync()).Id;
        _other = (await App.CreateUserAsync()).Id;
    }

    private async Task<T> WithStoreAsync<T>(Func<IShoppingListStore, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IShoppingListStore>());
    }

    private static ShoppingListAddition Manual(Guid productId) => new(productId, IsManual: true, []);

    private static ShoppingListAddition FromRecipe(Guid productId, Guid recipeId, int position, Quantity quantity) =>
        new(productId, IsManual: false, [new ShoppingListSourceLine(recipeId, position, quantity)]);

    private Task<AddShoppingListOutcome> StoreAddAsync(Guid user, int limit, params ShoppingListAddition[] additions) =>
        WithStoreAsync(store => store.AddAsync(user, additions, limit, null, Token));

    private Task<AddShoppingListOutcome> StoreAddWithServingsAsync(
        Guid user,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        params ShoppingListAddition[] additions) =>
        WithStoreAsync(store => store.AddAsync(user, additions, 10, servingsByRecipe, Token));

    private Task<IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)>> ServingsFor(Guid user) =>
        WithStoreAsync(store => store.ListRecipeServingsAsync(user, Token));

    private Task<IReadOnlyList<ShoppingListItemRecord>> ListFor(Guid user) => WithStoreAsync(store => store.ListAsync(user, Token));

    // ---------------------------------------------------------------- the registration

    [Fact]
    public async Task ThePortIsRegistered_AndAnEmptyListIsEmpty()
    {
        await StartWithUsersAsync();

        (await ListFor(_user)).ShouldBeEmpty();
        (await ListFor(Guid.NewGuid())).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- AddAsync outcomes

    [Fact]
    public async Task AddAsync_NewItems_AreInsertedWithTheLinesAndTheClock()
    {
        await StartWithUsersAsync();

        var outcome = await StoreAddAsync(
            _user,
            10,
            FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)),
            Manual(ShoppingSeed.Sugar));

        outcome.ShouldBe(new AddShoppingListOutcome(false, 2, 0, 0, 2));
        var items = await ListFor(_user);
        var tomato = items.Single(i => i.ProductId == ShoppingSeed.Tomato);
        tomato.IsManual.ShouldBeFalse();
        tomato.IsChecked.ShouldBeFalse();
        tomato.Lines.ShouldBe([new ShoppingListSourceLine(ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram))]);
        items.Single(i => i.ProductId == ShoppingSeed.Sugar).IsManual.ShouldBeTrue();
        items.ShouldAllBe(i => Math.Abs((i.AddedAt - App.Clock.GetUtcNow().UtcDateTime).TotalSeconds) < 30);
    }

    [Fact]
    public async Task AddAsync_AnEmptyBatch_IsANoOp()
    {
        await StartWithUsersAsync();

        var outcome = await StoreAddAsync(_user, 3);

        outcome.ShouldBe(new AddShoppingListOutcome(false, 0, 0, 0, 0));
    }

    [Fact]
    public async Task AddAsync_OverTheLimit_WritesNothing_AndReportsTheCurrentCount()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 3, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Salt));

        var outcome = await StoreAddAsync(_user, 3, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Flour), Manual(ShoppingSeed.Milk));

        outcome.ShouldBe(new AddShoppingListOutcome(true, 0, 0, 0, 2));
        (await ListFor(_user)).Select(i => i.ProductId).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Salt], ignoreOrder: true);
    }

    [Fact]
    public async Task AddAsync_LimitZero_RefusesAnyNewItem_ButAllowsAnEmptyBatch()
    {
        await StartWithUsersAsync();

        (await StoreAddAsync(_user, 0, Manual(ShoppingSeed.Tomato))).LimitReached.ShouldBeTrue();
        (await StoreAddAsync(_user, 0)).LimitReached.ShouldBeFalse();
    }

    [Fact]
    public async Task AddAsync_ExistingItem_GainsOnlyTheLinesOfRecipesItDoesNotHaveYet()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Flour, ShoppingSeed.Cake, 1, Quantity.Of(200, Unit.Gram)));

        // The cake again with a different amount and another line: ignored (amounts are copied once). The pasta: new.
        var outcome = await StoreAddAsync(
            _user,
            10,
            new ShoppingListAddition(
                ShoppingSeed.Flour,
                false,
                [
                    new ShoppingListSourceLine(ShoppingSeed.Cake, 1, Quantity.Of(999, Unit.Gram)),
                    new ShoppingListSourceLine(ShoppingSeed.Cake, 2, Quantity.Of(50, Unit.Gram)),
                    new ShoppingListSourceLine(ShoppingSeed.Pasta, 2, Quantity.Of(300, Unit.Gram)),
                ]));

        outcome.ShouldBe(new AddShoppingListOutcome(false, 0, 1, 0, 1));
        // Compared as a set: the port orders by SQL Server's uniqueidentifier order, which is not .NET's Guid order.
        (await ListFor(_user)).Single().Lines.ShouldBe(
            [
                new ShoppingListSourceLine(ShoppingSeed.Cake, 1, Quantity.Of(200, Unit.Gram)),
                new ShoppingListSourceLine(ShoppingSeed.Pasta, 2, Quantity.Of(300, Unit.Gram)),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task AddAsync_UpdatesUpdatedAtOnlyWhenSomethingChanged_AndKeepsAddedAt()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)));
        var created = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));

        App.Clock.Advance(TimeSpan.FromHours(1));
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)));
        var unchanged = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));

        App.Clock.Advance(TimeSpan.FromHours(1));
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Pasta, 1, Quantity.Of(150, Unit.Gram)));
        var updated = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));

        unchanged.UpdatedAt.ShouldBe(created.UpdatedAt);
        updated.AddedAt.ShouldBe(created.AddedAt);
        updated.UpdatedAt.ShouldBeGreaterThan(created.UpdatedAt.AddMinutes(100));
    }

    [Fact]
    public async Task AddAsync_TheManualFlip_NeverGoesBack_AndUnChecks()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)));
        await WithStoreAsync(store => store.SetCheckedAsync(_user, ShoppingSeed.Tomato, true, Token));

        var flip = await StoreAddAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        var repeat = await StoreAddAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        var fromRecipeAgain = await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)));

        flip.ShouldBe(new AddShoppingListOutcome(false, 0, 1, 0, 1));
        repeat.ShouldBe(new AddShoppingListOutcome(false, 0, 0, 1, 1));
        fromRecipeAgain.ShouldBe(new AddShoppingListOutcome(false, 0, 0, 1, 1));
        var item = (await ListFor(_user)).Single();
        item.IsManual.ShouldBeTrue();
        item.IsChecked.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- AddAsync contract violations

    [Fact]
    public async Task AddAsync_TheSameProductTwiceInOneCall_IsAProgrammingError_NothingIsWritten()
    {
        await StartWithUsersAsync();

        await Should.ThrowAsync<ArgumentException>(() => StoreAddAsync(_user, 10, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Tomato)));

        (await ListFor(_user)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddAsync_ADuplicateRecipePositionLine_IsAProgrammingError_NothingIsWritten()
    {
        await StartWithUsersAsync();
        var twice = new ShoppingListAddition(
            ShoppingSeed.Tomato,
            false,
            [
                new ShoppingListSourceLine(ShoppingSeed.Soup, 1, Quantity.Of(1, Unit.Gram)),
                new ShoppingListSourceLine(ShoppingSeed.Soup, 1, Quantity.Of(2, Unit.Gram)),
            ]);

        await Should.ThrowAsync<ArgumentException>(() => StoreAddAsync(_user, 10, twice));

        (await ListFor(_user)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddAsync_ANegativeLimit_IsRejected()
    {
        await StartWithUsersAsync();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => StoreAddAsync(_user, -1, Manual(ShoppingSeed.Tomato)));
    }

    // ---------------------------------------------------------------- foreign keys become EntityNotFoundException

    [Fact]
    public async Task AddAsync_AnUnknownRecipe_IsEntityNotFound_AndTheWholeBatchRollsBack()
    {
        await StartWithUsersAsync();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(() => StoreAddAsync(
            _user,
            10,
            Manual(ShoppingSeed.Salt),
            FromRecipe(ShoppingSeed.Tomato, Guid.NewGuid(), 1, Quantity.Of(1, Unit.Gram))));

        ex.Entity.ShouldBe("Recipe");
        (await ListFor(_user)).ShouldBeEmpty("the good addition of the same call must not stay");
    }

    [Fact]
    public async Task AddAsync_AnUnknownProduct_IsEntityNotFound()
    {
        await StartWithUsersAsync();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(() => StoreAddAsync(_user, 10, Manual(Guid.NewGuid())));

        ex.Entity.ShouldBe("Product");
        (await ListFor(_user)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddAsync_AnUnknownUser_IsEntityNotFound()
    {
        await StartWithUsersAsync();

        var ex = await Should.ThrowAsync<EntityNotFoundException>(() => StoreAddAsync(Guid.NewGuid(), 10, Manual(ShoppingSeed.Tomato)));

        ex.Entity.ShouldBe("User");
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count()))).ShouldBe(0);
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public async Task ListAsync_IsOldestFirst_AndEachItemsLinesAreByRecipeThenPosition()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, Manual(ShoppingSeed.Sugar));
        App.Clock.Advance(TimeSpan.FromMinutes(1));
        await StoreAddAsync(
            _user,
            10,
            new ShoppingListAddition(
                ShoppingSeed.Flour,
                false,
                [
                    new ShoppingListSourceLine(ShoppingSeed.Pasta, 2, Quantity.Of(300, Unit.Gram)),
                    new ShoppingListSourceLine(ShoppingSeed.Cake, 2, Quantity.Of(50, Unit.Gram)),
                    new ShoppingListSourceLine(ShoppingSeed.Cake, 1, Quantity.Of(200, Unit.Gram)),
                ]));

        var items = await ListFor(_user);

        items.Select(i => i.ProductId).ShouldBe([ShoppingSeed.Sugar, ShoppingSeed.Flour]);
        // The lines must come in the database's own (RecipeId, Position) order.
        var expected = await WithDbAsync(db => db.ShoppingListItemSources
            .Where(s => s.UserId == _user && s.ProductId == ShoppingSeed.Flour)
            .OrderBy(s => s.RecipeId)
            .ThenBy(s => s.Position)
            .Select(s => new { s.RecipeId, s.Position })
            .ToListAsync(Token));
        items[1].Lines.Select(l => (l.RecipeId, l.Position)).ShouldBe(expected.Select(e => (e.RecipeId, e.Position)));
        items[1].Lines.Count.ShouldBe(3);
    }

    // ---------------------------------------------------------------- the single-statement writes

    [Fact]
    public async Task SetCheckedAsync_TrueWhenOnTheList_EvenWithoutAChange_FalseWhenNot_AndMovesUpdatedAtOnlyOnAChange()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        var created = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));

        App.Clock.Advance(TimeSpan.FromHours(1));
        (await WithStoreAsync(s => s.SetCheckedAsync(_user, ShoppingSeed.Tomato, false, Token))).ShouldBeTrue();
        var same = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));
        (await WithStoreAsync(s => s.SetCheckedAsync(_user, ShoppingSeed.Tomato, true, Token))).ShouldBeTrue();
        var changed = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().SingleAsync(Token));

        same.UpdatedAt.ShouldBe(created.UpdatedAt);
        changed.IsChecked.ShouldBeTrue();
        changed.UpdatedAt.ShouldBeGreaterThan(created.UpdatedAt.AddMinutes(30));
        (await WithStoreAsync(s => s.SetCheckedAsync(_user, ShoppingSeed.Milk, true, Token))).ShouldBeFalse();
    }

    [Fact]
    public async Task EveryWrite_IsScopedToTheOwner_AnotherUsersItemIsNeverTouched()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)), Manual(ShoppingSeed.Sugar));

        (await WithStoreAsync(s => s.SetCheckedAsync(_other, ShoppingSeed.Tomato, true, Token))).ShouldBeFalse();
        (await WithStoreAsync(s => s.RemoveAsync(_other, ShoppingSeed.Tomato, Token))).ShouldBeFalse();
        (await WithStoreAsync(s => s.RemoveManyAsync(_other, [ShoppingSeed.Tomato, ShoppingSeed.Sugar], Token))).ShouldBe(0);
        (await WithStoreAsync(s => s.ClearAsync(_other, Token))).ShouldBe(0);

        var items = await ListFor(_user);
        items.Count.ShouldBe(2);
        items.ShouldAllBe(i => !i.IsChecked);
        items.Single(i => i.ProductId == ShoppingSeed.Tomato).Lines.Count.ShouldBe(1);
    }

    [Fact]
    public async Task RemoveAsync_ReturnsWhetherItWasThere_AndTakesTheSourcesAlong()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Quantity.Of(200, Unit.Gram)));

        (await WithStoreAsync(s => s.RemoveAsync(_user, ShoppingSeed.Tomato, Token))).ShouldBeTrue();
        (await WithStoreAsync(s => s.RemoveAsync(_user, ShoppingSeed.Tomato, Token))).ShouldBeFalse();

        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count()))).ShouldBe(0);
    }

    [Fact]
    public async Task RemoveManyAsync_AnEmptyCollection_RemovesNothing_AndClearAsyncCountsTheItems()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Salt), Manual(ShoppingSeed.Sugar));

        (await WithStoreAsync(s => s.RemoveManyAsync(_user, [], Token))).ShouldBe(0);
        (await WithStoreAsync(s => s.RemoveManyAsync(_user, [ShoppingSeed.Salt, ShoppingSeed.Milk], Token))).ShouldBe(1);
        (await WithStoreAsync(s => s.ClearAsync(_user, Token))).ShouldBe(2);
        (await WithStoreAsync(s => s.ClearAsync(_user, Token))).ShouldBe(0);
    }

    // ---------------------------------------------------------------- servings

    private static readonly Quantity Grams = Quantity.Of(200, Unit.Gram);

    private static IReadOnlyDictionary<Guid, int> Servings(Guid recipeId, int servings) => new Dictionary<Guid, int> { [recipeId] = servings };

    private async Task<int> ServingsRowsAsync(Guid user) =>
        await WithDbAsync(db => db.ShoppingListRecipes.CountAsync(r => r.UserId == user, Token));

    [Fact]
    public async Task AddAsync_WithoutServings_CreatesTheRowAtTheBaseServings()
    {
        await StartWithUsersAsync();

        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        (await ServingsFor(_user)).ShouldBe([(ShoppingSeed.Soup, 4, 4)]);
    }

    [Fact]
    public async Task AddAsync_WithServings_CreatesTheRowAtThatValue()
    {
        await StartWithUsersAsync();

        await StoreAddWithServingsAsync(_user, Servings(ShoppingSeed.Soup, 6), FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        (await ServingsFor(_user)).ShouldBe([(ShoppingSeed.Soup, 6, 4)]);
    }

    [Fact]
    public async Task AddAsync_WithoutServings_KeepsAnExistingRowsValue()
    {
        await StartWithUsersAsync();
        await StoreAddWithServingsAsync(_user, Servings(ShoppingSeed.Soup, 6), FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Salt, ShoppingSeed.Soup, 2, Quantity.ToTaste));

        (await ServingsFor(_user)).ShouldBe([(ShoppingSeed.Soup, 6, 4)]);
    }

    [Fact]
    public async Task AddAsync_WithServings_OverwritesAnExistingRow_EvenWhenNothingElseChanged()
    {
        await StartWithUsersAsync();
        await StoreAddWithServingsAsync(_user, Servings(ShoppingSeed.Soup, 6), FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        await StoreAddWithServingsAsync(_user, Servings(ShoppingSeed.Soup, 2), FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        (await ServingsFor(_user)).ShouldBe([(ShoppingSeed.Soup, 2, 4)]);
    }

    [Fact]
    public async Task AddAsync_OverTheLimit_WritesNoServingsRow()
    {
        await StartWithUsersAsync();

        var capped = await WithStoreAsync(s => s.AddAsync(_user, [Manual(ShoppingSeed.Tomato)], 0, Servings(ShoppingSeed.Soup, 6), Token));

        capped.LimitReached.ShouldBeTrue();
        (await ServingsRowsAsync(_user)).ShouldBe(0);
    }

    [Fact]
    public async Task SetServingsAsync_TrueForARecipeOnTheList_AndChangesOnlyTheCallersRow()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_user, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));
        await StoreAddAsync(_other, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        (await WithStoreAsync(s => s.SetServingsAsync(_user, ShoppingSeed.Soup, 9, Token))).ShouldBeTrue();
        (await WithStoreAsync(s => s.SetServingsAsync(_user, ShoppingSeed.Soup, 9, Token))).ShouldBeTrue("also with an unchanged value");

        (await ServingsFor(_user)).ShouldBe([(ShoppingSeed.Soup, 9, 4)]);
        (await ServingsFor(_other)).ShouldBe([(ShoppingSeed.Soup, 4, 4)]);
    }

    [Fact]
    public async Task SetServingsAsync_False_ForARecipeNotOnTheList_OrOnlyOnAnotherUsersList()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(_other, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        (await WithStoreAsync(s => s.SetServingsAsync(_user, ShoppingSeed.Soup, 9, Token))).ShouldBeFalse();
        (await WithStoreAsync(s => s.SetServingsAsync(_user, ShoppingSeed.Pasta, 9, Token))).ShouldBeFalse();

        (await ServingsFor(_user)).ShouldBeEmpty();
        (await ServingsFor(_other)).ShouldBe([(ShoppingSeed.Soup, 4, 4)]);
    }

    /// <summary>The list holds tomato (soup, pasta) and salt (soup): the soup is sourced by two items.</summary>
    private async Task SeedTwoItemsAsync()
    {
        await StartWithUsersAsync();
        await StoreAddAsync(
            _user,
            10,
            new ShoppingListAddition(
                ShoppingSeed.Tomato,
                false,
                [new ShoppingListSourceLine(ShoppingSeed.Soup, 1, Grams), new ShoppingListSourceLine(ShoppingSeed.Pasta, 1, Quantity.Of(150, Unit.Gram))]),
            FromRecipe(ShoppingSeed.Salt, ShoppingSeed.Soup, 2, Quantity.ToTaste));
    }

    [Fact]
    public async Task RemoveAsync_DropsTheServingsRow_WhenTheLastSourceGoes_AndKeepsItWhileAnotherItemSourcesIt()
    {
        await SeedTwoItemsAsync();

        await WithStoreAsync(s => s.RemoveAsync(_user, ShoppingSeed.Tomato, Token));

        // The pasta was only on the tomato; the soup is still sourced by the salt.
        (await ServingsFor(_user)).Select(r => r.RecipeId).ShouldBe([ShoppingSeed.Soup]);

        await WithStoreAsync(s => s.RemoveAsync(_user, ShoppingSeed.Salt, Token));
        (await ServingsRowsAsync(_user)).ShouldBe(0);
    }

    [Fact]
    public async Task RemoveManyAsync_DropsTheServingsRow_WhenTheLastSourceGoes_AndKeepsItWhileAnotherItemSourcesIt()
    {
        await SeedTwoItemsAsync();

        await WithStoreAsync(s => s.RemoveManyAsync(_user, [ShoppingSeed.Tomato], Token));
        (await ServingsFor(_user)).Select(r => r.RecipeId).ShouldBe([ShoppingSeed.Soup]);

        await WithStoreAsync(s => s.RemoveManyAsync(_user, [ShoppingSeed.Salt], Token));
        (await ServingsRowsAsync(_user)).ShouldBe(0);
    }

    [Fact]
    public async Task ClearAsync_DropsEveryServingsRow_OfTheCallerOnly()
    {
        await SeedTwoItemsAsync();
        await StoreAddAsync(_other, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        await WithStoreAsync(s => s.ClearAsync(_user, Token));

        (await ServingsRowsAsync(_user)).ShouldBe(0);
        (await ServingsRowsAsync(_other)).ShouldBe(1);
    }

    [Fact]
    public async Task ServingsRows_CascadeAway_WithTheRecipe_AndWithTheUser()
    {
        await SeedTwoItemsAsync();
        await StoreAddAsync(_other, 10, FromRecipe(ShoppingSeed.Tomato, ShoppingSeed.Soup, 1, Grams));

        await WithDbAsync(async db => await db.Recipes.Where(r => r.Id == ShoppingSeed.Pasta).ExecuteDeleteAsync(Token));
        (await ServingsFor(_user)).Select(r => r.RecipeId).ShouldBe([ShoppingSeed.Soup]);

        await WithDbAsync(async db => await db.Users.Where(u => u.Id == _user).ExecuteDeleteAsync(Token));
        (await ServingsRowsAsync(_user)).ShouldBe(0);
        (await ServingsRowsAsync(_other)).ShouldBe(1);
    }
}
