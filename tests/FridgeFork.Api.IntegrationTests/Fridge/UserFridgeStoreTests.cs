using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// <see cref="IUserFridgeStore"/> against SQL Server, called directly: the contract of the port's XML docs (the cap, the
/// merge modes, the clock, ownership, concurrency). The routes are covered through the API in the other classes.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class UserFridgeStoreTests(SqlServerFixture database) : DatabaseTest(database)
{
    private Guid _user;
    private Guid _other;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task StartWithUsersAsync()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        _user = (await App.CreateUserAsync()).Id;
        _other = (await App.CreateUserAsync()).Id;
    }

    private async Task<T> WithStoreAsync<T>(Func<IUserFridgeStore, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IUserFridgeStore>());
    }

    /// <summary>
    /// A store over the runtime connection with retry off, for the concurrency tests: a deadlock victim or a lost race
    /// must fail the test rather than be retried by EF. Built on the same clock as the API.
    /// </summary>
    private IUserFridgeStore NoRetryStore()
    {
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(Database.ApiConnectionString, enableRetryOnFailure: false);
        return new UserFridgeStore(builder.Options, App.Clock);
    }

    private Task<AddFridgeOutcome> AddWithoutRetryAsync(Guid user, int limit, params FridgeAddition[] additions) =>
        NoRetryStore().AddAsync(user, additions, limit, FridgeMergeMode.Replace, Token);

    private Task<AddFridgeOutcome> AddAsync(Guid user, int limit, FridgeMergeMode mode, params FridgeAddition[] additions) =>
        WithStoreAsync(store => store.AddAsync(user, additions, limit, mode, Token));

    private Task<AddFridgeOutcome> ReplaceAsync(Guid user, int limit, params FridgeAddition[] additions) =>
        AddAsync(user, limit, FridgeMergeMode.Replace, additions);

    private static FridgeAddition Manual(Guid productId, Quantity? quantity = null, DateOnly? expiresOn = null) =>
        new(productId, quantity, expiresOn, FridgeItemSource.Manual);

    private Task<IReadOnlyList<FridgeItemRecord>> ListFor(Guid user) => WithStoreAsync(store => store.ListAsync(user, Token));

    private async Task<FridgeItemRecord> ItemOf(Guid user, Guid productId) =>
        (await ListFor(user)).Single(i => i.ProductId == productId);

    private Task<bool> UpdateAsync(Guid user, Guid productId, FridgeItemPatch patch) =>
        WithStoreAsync(store => store.UpdateAsync(user, productId, patch, Token));

    private void Tick(TimeSpan by) => App.Clock.Advance(by);

    private async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    private async Task<int> RowsOfAsync(Guid user) =>
        await WithDbAsync(db => Task.FromResult(db.UserFridgeItems.Count(i => db.Fridges.Any(f => f.Id == i.FridgeId && f.UserId == user))));

    // ---------------------------------------------------------------- list

    [Fact]
    public async Task List_IsOrderedByAddedAt_ThenProductId_AndNeverShowsAnotherUsersRows()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        Tick(TimeSpan.FromMinutes(1));
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Salt), Manual(ShoppingSeed.Egg));
        await ReplaceAsync(_other, 10, Manual(ShoppingSeed.Milk));

        var mine = await ListFor(_user);

        // Tomato first (added earlier); Egg and Salt share a timestamp, so they come by product id.
        mine.Select(i => i.ProductId).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Egg, ShoppingSeed.Salt]);
        (await ListFor(_other)).Select(i => i.ProductId).ShouldBe([ShoppingSeed.Milk]);
        (await ListFor(Guid.NewGuid())).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- new items

    [Fact]
    public async Task ANewItem_IsUnspecified_AndHasOneNowForAddedAndUpdated()
    {
        await StartWithUsersAsync();
        var before = Now;

        var outcome = await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato));

        outcome.ShouldBe(new AddFridgeOutcome(false, 1, 0, 0, 1));
        var item = await ItemOf(_user, ShoppingSeed.Tomato);
        item.Quantity.ShouldBe(Quantity.Unspecified);
        item.ExpiresOn.ShouldBeNull();
        item.Source.ShouldBe(FridgeItemSource.Manual);
        item.AddedAt.ShouldBe(item.UpdatedAt);
        item.AddedAt.ShouldBeGreaterThanOrEqualTo(before.AddSeconds(-1));
        item.AddedAt.ShouldBeLessThanOrEqualTo(Now);
    }

    [Fact]
    public async Task ANewItem_KeepsItsQuantityExpiryAndSource()
    {
        await StartWithUsersAsync();
        var expiry = new DateOnly(2027, 2, 14);

        await AddAsync(_user, 10, FridgeMergeMode.Replace, new FridgeAddition(ShoppingSeed.Milk, Quantity.Of(1, Unit.Litre), expiry, FridgeItemSource.Scan));

        var item = await ItemOf(_user, ShoppingSeed.Milk);
        item.Quantity.ShouldBe(Quantity.Of(1, Unit.Litre));
        item.ExpiresOn.ShouldBe(expiry);
        item.Source.ShouldBe(FridgeItemSource.Scan);
    }

    // ---------------------------------------------------------------- the cap

    [Fact]
    public async Task OverTheCap_WritesNothing_NotEvenTheMergesOfTheOtherAdditions()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 2, Manual(ShoppingSeed.Tomato));

        var outcome = await ReplaceAsync(
            _user,
            2,
            Manual(ShoppingSeed.Tomato, Quantity.Of(2, Unit.Piece)),
            Manual(ShoppingSeed.Milk),
            Manual(ShoppingSeed.Egg));

        outcome.ShouldBe(new AddFridgeOutcome(LimitReached: true, Added: 0, Updated: 0, Unchanged: 0, TotalCount: 1));
        (await RowsOfAsync(_user)).ShouldBe(1);
        (await ItemOf(_user, ShoppingSeed.Tomato)).Quantity.ShouldBe(Quantity.Unspecified, "the merge of tomato must not be written either");
    }

    [Fact]
    public async Task AnAddTouchingOnlyExistingItems_NeverHitsTheCap()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 1, Manual(ShoppingSeed.Tomato));

        var outcome = await ReplaceAsync(_user, 1, Manual(ShoppingSeed.Tomato, Quantity.Of(300, Unit.Gram)));

        outcome.LimitReached.ShouldBeFalse();
        outcome.Updated.ShouldBe(1);
        outcome.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task ZeroNewItems_NeverHitTheCap_EvenAtLimitZero()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 1, Manual(ShoppingSeed.Tomato));

        var outcome = await ReplaceAsync(_user, 0, Manual(ShoppingSeed.Tomato));

        outcome.LimitReached.ShouldBeFalse();
        outcome.Unchanged.ShouldBe(1);
        outcome.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task ANewItemAtLimitZero_IsRefused()
    {
        await StartWithUsersAsync();

        var outcome = await ReplaceAsync(_user, 0, Manual(ShoppingSeed.Tomato));

        outcome.LimitReached.ShouldBeTrue();
        outcome.TotalCount.ShouldBe(0);
        (await RowsOfAsync(_user)).ShouldBe(0);
    }

    // ---------------------------------------------------------------- replace mode

    [Fact]
    public async Task Replace_ProvidedValuesReplace_NullValuesKeep_AndSourceAndAddedAtNeverChange()
    {
        await StartWithUsersAsync();
        await AddAsync(_user, 10, FridgeMergeMode.Replace, new FridgeAddition(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1), FridgeItemSource.Manual));
        var original = await ItemOf(_user, ShoppingSeed.Tomato);
        Tick(TimeSpan.FromHours(1));

        var outcome = await AddAsync(_user, 10, FridgeMergeMode.Replace,
            new FridgeAddition(ShoppingSeed.Tomato, Quantity.Of(300, Unit.Gram), null, FridgeItemSource.Scan));

        outcome.ShouldBe(new AddFridgeOutcome(false, 0, 1, 0, 1));
        var item = await ItemOf(_user, ShoppingSeed.Tomato);
        item.Quantity.ShouldBe(Quantity.Of(300, Unit.Gram));
        item.ExpiresOn.ShouldBe(new DateOnly(2027, 1, 1), "a null expiry keeps the stored one");
        item.Source.ShouldBe(FridgeItemSource.Manual);
        item.AddedAt.ShouldBe(original.AddedAt);
        item.UpdatedAt.ShouldBeGreaterThan(original.UpdatedAt);
    }

    [Fact]
    public async Task Replace_ANullQuantityNeverClearsAStoredOne()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram)));

        var outcome = await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato));

        outcome.Unchanged.ShouldBe(1);
        (await ItemOf(_user, ShoppingSeed.Tomato)).Quantity.ShouldBe(Quantity.Of(200, Unit.Gram));
    }

    [Fact]
    public async Task Replace_AnExpiryAloneReplacesOnlyTheExpiry()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram)));
        Tick(TimeSpan.FromMinutes(5));

        var outcome = await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, expiresOn: new DateOnly(2028, 5, 5)));

        outcome.Updated.ShouldBe(1);
        var item = await ItemOf(_user, ShoppingSeed.Tomato);
        item.Quantity.ShouldBe(Quantity.Of(200, Unit.Gram));
        item.ExpiresOn.ShouldBe(new DateOnly(2028, 5, 5));
    }

    [Fact]
    public async Task Replace_TheSameValues_AreUnchanged_AndUpdatedAtIsNotTouched()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1)));
        var original = await ItemOf(_user, ShoppingSeed.Tomato);
        Tick(TimeSpan.FromHours(2));

        var outcome = await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1)));

        outcome.ShouldBe(new AddFridgeOutcome(false, 0, 0, 1, 1));
        (await ItemOf(_user, ShoppingSeed.Tomato)).UpdatedAt.ShouldBe(original.UpdatedAt);
    }

    // ---------------------------------------------------------------- keep-existing mode (guest merge)

    [Fact]
    public async Task KeepExisting_LeavesTheStoredItemUntouched_AndAddsTheNewOnesAsGuestMerge()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram)));
        var before = await ItemOf(_user, ShoppingSeed.Tomato);
        Tick(TimeSpan.FromMinutes(3));

        var outcome = await AddAsync(_user, 10, FridgeMergeMode.KeepExisting,
            new FridgeAddition(ShoppingSeed.Tomato, Quantity.Of(999, Unit.Gram), new DateOnly(2029, 1, 1), FridgeItemSource.GuestMerge),
            new FridgeAddition(ShoppingSeed.Milk, null, null, FridgeItemSource.GuestMerge));

        outcome.ShouldBe(new AddFridgeOutcome(false, 1, 0, 1, 2));
        var tomato = await ItemOf(_user, ShoppingSeed.Tomato);
        tomato.Quantity.ShouldBe(before.Quantity);
        tomato.ExpiresOn.ShouldBeNull();
        tomato.Source.ShouldBe(FridgeItemSource.Manual);
        tomato.UpdatedAt.ShouldBe(before.UpdatedAt);
        (await ItemOf(_user, ShoppingSeed.Milk)).Source.ShouldBe(FridgeItemSource.GuestMerge);
    }

    // ---------------------------------------------------------------- degenerate inputs

    [Fact]
    public async Task AnEmptyAddition_WritesNothing_AndReportsTheCurrentTotal()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        var before = await ItemOf(_user, ShoppingSeed.Tomato);

        var outcome = await AddAsync(_user, 10, FridgeMergeMode.Replace);

        outcome.ShouldBe(new AddFridgeOutcome(false, 0, 0, 0, 1));
        (await ItemOf(_user, ShoppingSeed.Tomato)).UpdatedAt.ShouldBe(before.UpdatedAt);
    }

    [Fact]
    public async Task ADuplicateProductInOneCall_IsAnArgumentError()
    {
        await StartWithUsersAsync();

        await Should.ThrowAsync<ArgumentException>(() => ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Tomato)));
        (await RowsOfAsync(_user)).ShouldBe(0);
    }

    [Fact]
    public async Task AnUnknownProduct_IsEntityNotFound_AndNothingIsWritten()
    {
        await StartWithUsersAsync();

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato), Manual(Guid.NewGuid())));

        (await RowsOfAsync(_user)).ShouldBe(0);
    }

    // ---------------------------------------------------------------- concurrency

    [Fact]
    public async Task ConcurrentAdds_ForAUserWithNoRows_NeverExceedTheCap()
    {
        await StartWithUsersAsync();
        const int limit = 3;
        var products = new[] { ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Salt, ShoppingSeed.Basil };

        var outcomes = await Task.WhenAll(products.Select(p => AddWithoutRetryAsync(_user, limit, Manual(p))));

        outcomes.Count(o => o.LimitReached).ShouldBe(3);
        outcomes.Count(o => o.Added == 1).ShouldBe(3);
        (await RowsOfAsync(_user)).ShouldBe(3);
    }

    [Fact]
    public async Task ConcurrentAddsOfTheSameProduct_ForAUserWithNoRows_DoNotCollideOnTheKey()
    {
        await StartWithUsersAsync();

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AddWithoutRetryAsync(_user, 10, Manual(ShoppingSeed.Tomato))));

        outcomes.Sum(o => o.Added).ShouldBe(1);
        outcomes.Count(o => o.Added == 0 && !o.LimitReached).ShouldBe(3);
        (await RowsOfAsync(_user)).ShouldBe(1);
    }

    [Fact]
    public async Task ConcurrentAdds_ToAUserWithRows_StopAtTheCap_WithRetryOff()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 4, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Salt));
        var products = new[] { ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Basil, ShoppingSeed.Sugar };

        var outcomes = await Task.WhenAll(products.Select(p => AddWithoutRetryAsync(_user, 4, Manual(p))));

        outcomes.Sum(o => o.Added).ShouldBe(2, "two free slots of four");
        outcomes.Count(o => o.LimitReached).ShouldBe(3);
        outcomes.All(o => o.TotalCount <= 4).ShouldBeTrue();
        (await RowsOfAsync(_user)).ShouldBe(4);
    }

    [Fact]
    public async Task ConcurrentAddsOfTheSameProduct_ToAUserWithRows_WithRetryOff_DoNotCollide()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Salt));

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AddWithoutRetryAsync(_user, 10, Manual(ShoppingSeed.Tomato))));

        outcomes.Sum(o => o.Added).ShouldBe(1);
        outcomes.Count(o => o.Added == 0 && !o.LimitReached).ShouldBe(3);
        (await RowsOfAsync(_user)).ShouldBe(2);
    }

    // ---------------------------------------------------------------- update

    [Fact]
    public async Task Update_NullQuantityKeepsIt_AndAnUnchangedPatchTouchesNothing()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1)));
        var before = await ItemOf(_user, ShoppingSeed.Tomato);
        Tick(TimeSpan.FromHours(1));

        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(null, SetExpiresOn: false, null))).ShouldBeTrue();

        var after = await ItemOf(_user, ShoppingSeed.Tomato);
        after.Quantity.ShouldBe(before.Quantity);
        after.UpdatedAt.ShouldBe(before.UpdatedAt);
    }

    [Fact]
    public async Task Update_UnspecifiedClearsTheQuantity()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram)));
        Tick(TimeSpan.FromMinutes(1));

        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(Quantity.Unspecified, SetExpiresOn: false, null))).ShouldBeTrue();

        (await ItemOf(_user, ShoppingSeed.Tomato)).Quantity.ShouldBe(Quantity.Unspecified);
    }

    [Fact]
    public async Task Update_ExpiryIsIgnoredUnlessSetExpiresOnIsTrue()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, expiresOn: new DateOnly(2027, 1, 1)));

        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(null, SetExpiresOn: false, new DateOnly(2030, 1, 1)))).ShouldBeTrue();

        (await ItemOf(_user, ShoppingSeed.Tomato)).ExpiresOn.ShouldBe(new DateOnly(2027, 1, 1));
    }

    [Fact]
    public async Task Update_SetExpiresOnWithNullClearsTheExpiry_AndLeavesTheQuantity()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1)));

        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(null, SetExpiresOn: true, null))).ShouldBeTrue();

        var item = await ItemOf(_user, ShoppingSeed.Tomato);
        item.ExpiresOn.ShouldBeNull();
        item.Quantity.ShouldBe(Quantity.Of(200, Unit.Gram));
    }

    [Fact]
    public async Task Update_QuantityAndExpiryChangeIndependently()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), new DateOnly(2027, 1, 1)));

        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(Quantity.Of(1, Unit.Piece), SetExpiresOn: true, new DateOnly(2028, 9, 9)))).ShouldBeTrue();

        var item = await ItemOf(_user, ShoppingSeed.Tomato);
        item.Quantity.ShouldBe(Quantity.Of(1, Unit.Piece));
        item.ExpiresOn.ShouldBe(new DateOnly(2028, 9, 9));
        item.Source.ShouldBe(FridgeItemSource.Manual);
    }

    [Fact]
    public async Task Update_OfAnItemNotInTheFridge_IsFalse_AndOfAnotherUsersItemToo()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_other, 10, Manual(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram)));

        (await UpdateAsync(_user, ShoppingSeed.Milk, new FridgeItemPatch(Quantity.Unspecified, SetExpiresOn: false, null))).ShouldBeFalse();
        (await UpdateAsync(_user, ShoppingSeed.Tomato, new FridgeItemPatch(Quantity.Unspecified, SetExpiresOn: false, null))).ShouldBeFalse();

        (await ItemOf(_other, ShoppingSeed.Tomato)).Quantity.ShouldBe(Quantity.Of(200, Unit.Gram));
    }

    // ---------------------------------------------------------------- remove and clear

    [Fact]
    public async Task Remove_IsIdempotent_AndScopedToTheOwner()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato));
        await ReplaceAsync(_other, 10, Manual(ShoppingSeed.Tomato));

        var first = await WithStoreAsync(store => store.RemoveAsync(_user, ShoppingSeed.Tomato, Token));
        var second = await WithStoreAsync(store => store.RemoveAsync(_user, ShoppingSeed.Tomato, Token));

        first.ShouldBeTrue();
        second.ShouldBeFalse();
        (await RowsOfAsync(_user)).ShouldBe(0);
        (await RowsOfAsync(_other)).ShouldBe(1);
    }

    [Fact]
    public async Task Clear_ReturnsTheCount_AndOnlyTouchesTheOwnersRows()
    {
        await StartWithUsersAsync();
        await ReplaceAsync(_user, 10, Manual(ShoppingSeed.Tomato), Manual(ShoppingSeed.Milk));
        await ReplaceAsync(_other, 10, Manual(ShoppingSeed.Egg));

        var removed = await WithStoreAsync(store => store.ClearAsync(_user, Token));
        var again = await WithStoreAsync(store => store.ClearAsync(_user, Token));

        removed.ShouldBe(2);
        again.ShouldBe(0);
        (await RowsOfAsync(_user)).ShouldBe(0);
        (await RowsOfAsync(_other)).ShouldBe(1);
    }
}
