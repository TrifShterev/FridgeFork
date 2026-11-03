using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>
/// The four small shopping-list use cases (check, remove one, remove many, delete the list): they need a signed-in
/// caller at any level (so a downgraded account can still clean up) and only ever pass the caller's own id on.
/// </summary>
public sealed class ShoppingListItemHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Guid Milk = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Flour = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    // ---------------------------------------------------------------- check

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetChecked_PassesTheCallersIdTheProductAndTheValue(bool isChecked)
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore();
        var handler = new SetShoppingListItemCheckedHandler(store, TestCaller.At(RoleLevel.User, userId));

        await handler.HandleAsync(new SetShoppingListItemCheckedCommand(Milk, new SetShoppingListItemCheckedRequest(isChecked)), Token);

        store.SetCheckedCalls.ShouldBe([(userId, Milk, isChecked)]);
    }

    [Fact]
    public async Task SetChecked_OnAnItemThatIsNotOnTheCallersList_Is404()
    {
        var store = new FakeShoppingListStore { SetCheckedResult = false };
        var handler = new SetShoppingListItemCheckedHandler(store, TestCaller.At(RoleLevel.User));

        var ex = await Should.ThrowAsync<EntityNotFoundException>(
            () => handler.HandleAsync(new SetShoppingListItemCheckedCommand(Milk, new SetShoppingListItemCheckedRequest(true)), Token));

        ex.Entity.ShouldBe("ShoppingListItem");
        ex.Id.ShouldBe(Milk.ToString());
    }

    [Fact]
    public async Task SetChecked_IsOpenToAnySignedInAccount_NotToGuests()
    {
        var command = new SetShoppingListItemCheckedCommand(Milk, new SetShoppingListItemCheckedRequest(true));

        await new SetShoppingListItemCheckedHandler(new FakeShoppingListStore(), TestCaller.WithoutRoles()).HandleAsync(command, Token);

        var store = new FakeShoppingListStore();
        var ex = await Should.ThrowAsync<AccessDeniedException>(() => new SetShoppingListItemCheckedHandler(store, TestCaller.Guest).HandleAsync(command, Token));
        ex.IsAuthenticated.ShouldBeFalse();
        store.SetCheckedCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task SetChecked_RejectsANullCommand() =>
        await Should.ThrowAsync<ArgumentNullException>(
            () => new SetShoppingListItemCheckedHandler(new FakeShoppingListStore(), TestCaller.At(RoleLevel.User)).HandleAsync(null!, Token));

    // ---------------------------------------------------------------- remove one

    [Fact]
    public async Task Remove_PassesTheCallersId_AndIsIdempotent()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore();
        var handler = new RemoveShoppingListItemHandler(store, TestCaller.At(RoleLevel.User, userId));

        await handler.HandleAsync(new ShoppingListItemCommand(Milk), Token);
        await handler.HandleAsync(new ShoppingListItemCommand(Milk), Token);

        store.RemoveCalls.ShouldBe([(userId, Milk), (userId, Milk)]);
    }

    [Fact]
    public async Task Remove_IsOpenToAnySignedInAccount_NotToGuests()
    {
        await new RemoveShoppingListItemHandler(new FakeShoppingListStore(), TestCaller.WithoutRoles()).HandleAsync(new ShoppingListItemCommand(Milk), Token);

        var store = new FakeShoppingListStore();
        await Should.ThrowAsync<AccessDeniedException>(() => new RemoveShoppingListItemHandler(store, TestCaller.Guest).HandleAsync(new ShoppingListItemCommand(Milk), Token));
        store.RemoveCalls.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- remove many

    [Fact]
    public async Task RemoveMany_PassesTheCallersIdAndDistinctIds_AndReturnsTheStoresCount()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore { RemoveManyResult = 2 };
        var handler = new RemoveShoppingListItemsHandler(store, TestCaller.At(RoleLevel.Pro, userId));

        var response = await handler.HandleAsync(new RemoveShoppingListItemsRequest([Milk, Flour, Milk]), Token);

        response.ShouldBe(new RemoveShoppingListItemsResponse(2));
        var call = store.RemoveManyCalls.ShouldHaveSingleItem();
        call.UserId.ShouldBe(userId);
        call.ProductIds.ShouldBe([Milk, Flour]);
    }

    [Fact]
    public async Task RemoveMany_IsOpenToAnySignedInAccount_NotToGuests()
    {
        var request = new RemoveShoppingListItemsRequest([Milk]);
        await new RemoveShoppingListItemsHandler(new FakeShoppingListStore(), TestCaller.WithoutRoles()).HandleAsync(request, Token);

        var store = new FakeShoppingListStore();
        await Should.ThrowAsync<AccessDeniedException>(() => new RemoveShoppingListItemsHandler(store, TestCaller.Guest).HandleAsync(request, Token));
        store.RemoveManyCalls.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- delete the list

    [Fact]
    public async Task Delete_ClearsTheCallersOwnList()
    {
        var userId = Guid.NewGuid();
        var store = new FakeShoppingListStore();

        await new DeleteShoppingListHandler(store, TestCaller.At(RoleLevel.User, userId)).HandleAsync(Token);

        store.ClearCalls.ShouldBe([userId]);
    }

    [Fact]
    public async Task Delete_IsOpenToAnySignedInAccount_NotToGuests()
    {
        await new DeleteShoppingListHandler(new FakeShoppingListStore(), TestCaller.WithoutRoles()).HandleAsync(Token);

        var store = new FakeShoppingListStore();
        await Should.ThrowAsync<AccessDeniedException>(() => new DeleteShoppingListHandler(store, TestCaller.Guest).HandleAsync(Token));
        store.ClearCalls.ShouldBeEmpty();
    }
}
