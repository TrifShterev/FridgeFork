using FluentValidation;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.MyFridge;

/// <summary>
/// The fridge handlers against an in-memory store: who may call, the add modes and their source, the cap answer, the
/// validation of product ids against the catalogue index, and what each change hands to the store. The merge and cap
/// rules themselves are the store's, tested against SQL Server.
/// </summary>
public sealed class FridgeHandlerTests
{
    private static readonly Guid Owner = TestCaller.DefaultUserId;
    private static readonly DateTime Now = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Guid Tomato => TestCatalogue.P("tomato");

    private static Guid Milk => TestCatalogue.P("milk");

    private static Guid Mystery => TestCatalogue.P("mystery");

    private static CatalogueIndex Kitchen() => new TestCatalogue()
        .Product("tomato", names: TestCatalogue.AllNames("Домат", "Tomato", "Tomaatti"))
        .Product("milk", names: TestCatalogue.AllNames("Мляко", "Milk", "Maito"))
        .Product("mystery", status: ProductStatus.PendingReview)
        .Index();

    private static AddFridgeItemDto Add(Guid productId, QuantityDto? quantity = null, DateOnly? expiresOn = null) =>
        new(productId, quantity, expiresOn);

    private static FridgeItemRecord Record(Guid productId, DateTime addedAt, Quantity? quantity = null, FridgeItemSource source = FridgeItemSource.Manual) =>
        new(productId, quantity ?? Quantity.Unspecified, null, source, addedAt, addedAt);

    private sealed record Rig(FakeUserFridgeStore Store, CatalogueIndex Index);

    private static Rig Build(CatalogueIndex? index = null) => new(new FakeUserFridgeStore(), index ?? Kitchen());

    private static AddFridgeItemsHandler AddHandler(Rig rig, TestCaller? caller = null, FridgeOptions? options = null) =>
        new(rig.Store, rig.Index, caller ?? TestCaller.At(RoleLevel.User), options ?? new FridgeOptions());

    // ---------------------------------------------------------------- who may do what

    [Fact]
    public async Task EveryFridgeUseCase_RefusesAGuestWith401()
    {
        var rig = Build();
        var guest = TestCaller.Guest;

        var ex =await Should.ThrowAsync<AccessDeniedException>(() =>
            AddHandler(rig, guest).HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token));
        ex.IsAuthenticated.ShouldBeFalse();

        var update = await Should.ThrowAsync<AccessDeniedException>(() =>
            new UpdateFridgeItemHandler(rig.Store, guest).HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(ClearQuantity: true)), Token));
        update.IsAuthenticated.ShouldBeFalse();

        var remove = await Should.ThrowAsync<AccessDeniedException>(() =>
            new RemoveFridgeItemHandler(rig.Store, guest).HandleAsync(new FridgeItemCommand(Tomato), Token));
        remove.IsAuthenticated.ShouldBeFalse();

        var clear = await Should.ThrowAsync<AccessDeniedException>(() => new ClearFridgeHandler(rig.Store, guest).HandleAsync(Token));
        clear.IsAuthenticated.ShouldBeFalse();

        var list = await Should.ThrowAsync<AccessDeniedException>(() =>
            new GetFridgeHandler(rig.Store, rig.Index, guest, new FridgeOptions()).HandleAsync(Language.En, Token));
        list.IsAuthenticated.ShouldBeFalse();

        rig.Store.AddCalls.ShouldBeEmpty();
        rig.Store.UpdateCalls.ShouldBeEmpty();
        rig.Store.RemoveCalls.ShouldBeEmpty();
        rig.Store.ClearCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Add_ASignedInAccountWithoutAUserRole_IsRefusedAs403()
    {
        var rig = Build();
        var ex = await Should.ThrowAsync<AccessDeniedException>(() =>
            AddHandler(rig, TestCaller.WithoutRoles()).HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token));
        ex.IsAuthenticated.ShouldBeTrue();
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    public async Task Add_IsOpenToEveryPaidOrFreeAccount(RoleLevel level)
    {
        var rig = Build();
        var response = await AddHandler(rig, TestCaller.At(level)).HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token);
        response.Added.ShouldBe(1);
        rig.Store.AddCalls.ShouldHaveSingleItem();
    }

    // ---------------------------------------------------------------- add: product checks

    [Fact]
    public async Task Add_AnUnknownProduct_IsA400OnItsIndex()
    {
        var rig = Build();
        var unknown = Guid.NewGuid();

        var ex = await Should.ThrowAsync<ValidationException>(() =>
            AddHandler(rig).HandleAsync(new AddFridgeItemsRequest([Add(Tomato), Add(unknown)]), Token));

        ex.Errors.Single().PropertyName.ShouldBe("items[1].productId");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Add_AProductAwaitingReview_IsNotAnActiveProduct()
    {
        var rig = Build();

        var ex = await Should.ThrowAsync<ValidationException>(() =>
            AddHandler(rig).HandleAsync(new AddFridgeItemsRequest([Add(Mystery)]), Token));

        ex.Errors.Single().PropertyName.ShouldBe("items[0].productId");
        rig.Store.AddCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Add_NullRequest_IsAnArgumentNullException()
    {
        var rig = Build();
        await Should.ThrowAsync<ArgumentNullException>(() => AddHandler(rig).HandleAsync(null!, Token));
    }

    // ---------------------------------------------------------------- add: modes and sources

    [Fact]
    public async Task NormalAdd_UsesReplaceMode_SourceManual_AndTheConfiguredCap()
    {
        var rig = Build();
        rig.Store.AddOutcome = new AddFridgeOutcome(false, 1, 1, 0, 6);

        var response = await AddHandler(rig, options: new FridgeOptions { MaxItems = 7 })
            .HandleAsync(new AddFridgeItemsRequest([Add(Tomato, new QuantityDto(Unit.Piece, 2m)), Add(Milk)]), Token);

        response.ShouldBe(new AddFridgeItemsResponse(Added: 1, Updated: 1, Unchanged: 0, TotalCount: 6));
        var call = rig.Store.AddCalls.ShouldHaveSingleItem();
        call.UserId.ShouldBe(Owner);
        call.Limit.ShouldBe(7);
        call.Mode.ShouldBe(FridgeMergeMode.Replace);
        call.Additions.Select(a => a.Source).ShouldAllBe(s => s == FridgeItemSource.Manual);
    }

    [Fact]
    public async Task GuestMerge_UsesKeepExisting_AndSourceGuestMerge()
    {
        var rig = Build();

        await AddHandler(rig).HandleAsync(new AddFridgeItemsRequest([Add(Tomato), Add(Milk)], GuestMerge: true), Token);

        var call = rig.Store.AddCalls.ShouldHaveSingleItem();
        call.Mode.ShouldBe(FridgeMergeMode.KeepExisting);
        call.Additions.Select(a => a.Source).ShouldAllBe(s => s == FridgeItemSource.GuestMerge);
    }

    [Fact]
    public async Task QuantityAndExpiry_ArePassedThroughToTheStore()
    {
        var rig = Build();
        var expiry = new DateOnly(2027, 3, 1);

        await AddHandler(rig).HandleAsync(
            new AddFridgeItemsRequest([Add(Tomato, new QuantityDto(Unit.Piece, 2m, 3m), expiry), Add(Milk)]),
            Token);

        var tomato = rig.Store.AddCalls.ShouldHaveSingleItem().Additions.Single(a => a.ProductId == Tomato);
        tomato.Quantity.ShouldBe(Quantity.Range(2m, 3m, Unit.Piece));
        tomato.ExpiresOn.ShouldBe(expiry);

        var milk = rig.Store.AddCalls[0].Additions.Single(a => a.ProductId == Milk);
        milk.Quantity.ShouldBeNull();
        milk.ExpiresOn.ShouldBeNull();
    }

    [Fact]
    public async Task ADuplicateProductThatSlipsPastTheValidator_IsAddedOnce()
    {
        var rig = Build();

        await AddHandler(rig).HandleAsync(new AddFridgeItemsRequest([Add(Tomato), Add(Tomato)]), Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().Additions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ANegativeCap_IsTreatedAsZero()
    {
        var rig = Build();

        await AddHandler(rig, options: new FridgeOptions { MaxItems = -5 })
            .HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token);

        rig.Store.AddCalls.ShouldHaveSingleItem().Limit.ShouldBe(0);
    }

    // ---------------------------------------------------------------- add: the cap

    [Fact]
    public async Task OverTheCap_IsA409FridgeFull_AndAddsNothing()
    {
        var rig = Build();
        rig.Store.AddOutcome = new AddFridgeOutcome(LimitReached: true, 0, 0, 0, TotalCount: 3);

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            AddHandler(rig, options: new FridgeOptions { MaxItems = 3 }).HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token));

        ex.Code.ShouldBe(FridgeProblemCodes.FridgeFull);
        FridgeProblemCodes.FridgeFull.ShouldBe("fridge-full");
    }

    [Fact]
    public async Task AnAddWithoutNewProducts_IsNotBlockedByTheCap_ByTheHandler()
    {
        // The store decides the cap (N = 0 never hits it); the handler only maps its outcome.
        var rig = Build();
        rig.Store.AddOutcome = new AddFridgeOutcome(false, 0, 0, 1, 3);

        var response = await AddHandler(rig, options: new FridgeOptions { MaxItems = 3 })
            .HandleAsync(new AddFridgeItemsRequest([Add(Tomato)]), Token);

        response.ShouldBe(new AddFridgeItemsResponse(0, 0, 1, 3));
    }

    // ---------------------------------------------------------------- update

    [Fact]
    public async Task Update_ItemNotInTheCallersFridge_IsA404()
    {
        var rig = Build();
        rig.Store.UpdateResult = false;

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
                .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(new QuantityDto(Unit.Piece, 1m))), Token));
    }

    [Fact]
    public async Task Update_TheOwnerIsTheCaller_NotAnyIdFromTheRequest()
    {
        var rig = Build();
        await new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
            .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(new QuantityDto(Unit.Piece, 1m))), Token);

        rig.Store.UpdateCalls.ShouldHaveSingleItem().UserId.ShouldBe(Owner);
    }

    [Fact]
    public async Task Update_QuantityOnly_LeavesTheExpiryAlone()
    {
        var rig = Build();
        await new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
            .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(new QuantityDto(Unit.Gram, 250m))), Token);

        var patch = rig.Store.UpdateCalls.ShouldHaveSingleItem().Patch;
        patch.Quantity.ShouldBe(Quantity.Of(250m, Unit.Gram));
        patch.SetExpiresOn.ShouldBeFalse();
        patch.ExpiresOn.ShouldBeNull();
    }

    [Fact]
    public async Task Update_ClearQuantity_StoresUnspecified()
    {
        var rig = Build();
        await new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
            .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(ClearQuantity: true)), Token);

        var patch = rig.Store.UpdateCalls.ShouldHaveSingleItem().Patch;
        patch.Quantity.ShouldBe(Quantity.Unspecified);
        patch.SetExpiresOn.ShouldBeFalse();
    }

    [Fact]
    public async Task Update_ExpiresOnOnly_SetsTheExpiryAndKeepsTheQuantity()
    {
        var rig = Build();
        var date = new DateOnly(2027, 6, 30);
        await new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
            .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(ExpiresOn: date)), Token);

        var patch = rig.Store.UpdateCalls.ShouldHaveSingleItem().Patch;
        patch.Quantity.ShouldBeNull();
        patch.SetExpiresOn.ShouldBeTrue();
        patch.ExpiresOn.ShouldBe(date);
    }

    [Fact]
    public async Task Update_ClearExpiresOn_SetsTheExpiryToNull()
    {
        var rig = Build();
        await new UpdateFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User))
            .HandleAsync(new UpdateFridgeItemCommand(Tomato, new UpdateFridgeItemRequest(ClearExpiresOn: true)), Token);

        var patch = rig.Store.UpdateCalls.ShouldHaveSingleItem().Patch;
        patch.Quantity.ShouldBeNull();
        patch.SetExpiresOn.ShouldBeTrue();
        patch.ExpiresOn.ShouldBeNull();
    }

    // ---------------------------------------------------------------- remove and clear are idempotent

    [Fact]
    public async Task Remove_OfAProductNotThere_IsNotAnError()
    {
        var rig = Build();
        rig.Store.RemoveResult = false;

        await new RemoveFridgeItemHandler(rig.Store, TestCaller.At(RoleLevel.User)).HandleAsync(new FridgeItemCommand(Tomato), Token);

        rig.Store.RemoveCalls.ShouldHaveSingleItem().UserId.ShouldBe(Owner);
    }

    [Fact]
    public async Task Clear_OfAnEmptyFridge_IsNotAnError()
    {
        var rig = Build();
        rig.Store.ClearResult = 0;

        await new ClearFridgeHandler(rig.Store, TestCaller.At(RoleLevel.User)).HandleAsync(Token);

        rig.Store.ClearCalls.ShouldHaveSingleItem().ShouldBe(Owner);
    }

    // ---------------------------------------------------------------- list

    [Fact]
    public async Task List_IsOldestFirst_ThenByProductId()
    {
        var rig = Build();
        var later = Record(Milk, Now.AddHours(2));
        var earlierB = Record(Tomato, Now);
        rig.Store.Records.AddRange([later, earlierB]);

        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token);

        list.Items.Select(i => i.ProductId).ShouldBe([Tomato, Milk]);
    }

    [Fact]
    public async Task List_TiesOnAddedAt_AreOrderedByProductId()
    {
        var rig = Build();
        rig.Store.Records.AddRange([Record(Milk, Now), Record(Tomato, Now)]);

        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token);

        var expected = new[] { Tomato, Milk }.OrderBy(id => id).ToArray();
        list.Items.Select(i => i.ProductId).ShouldBe(expected);
    }

    [Fact]
    public async Task List_NamesFollowTheRequestLanguage()
    {
        var rig = Build();
        rig.Store.Records.Add(Record(Tomato, Now));

        var english = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions()).HandleAsync(Language.En, Token);
        var finnish = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions()).HandleAsync(Language.Fi, Token);
        var bulgarian = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions()).HandleAsync(Language.Bg, Token);

        english.Items.Single().Name.ShouldBe("Tomato");
        finnish.Items.Single().Name.ShouldBe("Tomaatti");
        bulgarian.Items.Single().Name.ShouldBe("Домат");
    }

    [Fact]
    public async Task List_AQuantityWithNoAmount_ReadsBackAsNull_AndAnUnspecifiedOneAsNull()
    {
        var rig = Build();
        rig.Store.Records.AddRange([
            Record(Tomato, Now),
            Record(Milk, Now.AddMinutes(1), Quantity.Of(500m, Unit.Millilitre)),
        ]);

        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token);

        list.Items.Single(i => i.ProductId == Tomato).Quantity.ShouldBeNull();
        list.Items.Single(i => i.ProductId == Milk).Quantity.ShouldBe(new QuantityDto(Unit.Millilitre, 500m));
    }

    [Fact]
    public async Task List_CarriesExpiryAndSource()
    {
        var rig = Build();
        var expiry = new DateOnly(2027, 1, 15);
        rig.Store.Records.Add(new FridgeItemRecord(Tomato, Quantity.Unspecified, expiry, FridgeItemSource.Scan, Now, Now));

        var item = (await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token)).Items.Single();

        item.ExpiresOn.ShouldBe(expiry);
        item.Source.ShouldBe(FridgeItemSource.Scan);
        item.AddedAt.UtcDateTime.ShouldBe(Now);
    }

    [Fact]
    public async Task List_SkipsAProductTheIndexDoesNotKnow()
    {
        var rig = Build();
        rig.Store.Records.AddRange([Record(Tomato, Now), Record(Guid.NewGuid(), Now.AddMinutes(1))]);

        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token);

        list.Items.Select(i => i.ProductId).ShouldBe([Tomato]);
    }

    [Fact]
    public async Task List_ReportsTheConfiguredMaxItems()
    {
        var rig = Build();
        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions { MaxItems = 7 })
            .HandleAsync(Language.En, Token);
        list.MaxItems.ShouldBe(7);
        list.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task List_TheDefaultCapIsOneHundred()
    {
        var rig = Build();
        var list = await new GetFridgeHandler(rig.Store, rig.Index, TestCaller.At(RoleLevel.User), new FridgeOptions())
            .HandleAsync(Language.En, Token);
        list.MaxItems.ShouldBe(100);
    }
}
