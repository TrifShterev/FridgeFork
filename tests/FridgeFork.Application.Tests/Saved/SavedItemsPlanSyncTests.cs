using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Saved;

/// <summary>
/// The saved-items use cases over the plan rules: every saved-items handler syncs the rows with the caller's current plan
/// first (<see cref="SavedItemsPlanSync"/>), the caps come from the tier, and a guest is refused. The hide and restore
/// transitions themselves are SQL (<c>SavedItemsStore.SyncPlanAsync</c>) and are tested against SQL Server.
/// </summary>
public sealed class SavedItemsPlanSyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CatalogueIndex Catalogue() => new TestCatalogue()
        .Recipe("starter", Course.Starter, "x", ["a"])
        .Recipe("main", Course.Main, "x", ["b"])
        .Recipe("dessert", Course.Dessert, "x", ["c"])
        .Index();

    private static SavedRecipeCommand Recipe(string key) => new(TestCatalogue.R(key));

    private static SaveMenuCommand Menu()
    {
        var starter = TestCatalogue.R("starter");
        var main = TestCatalogue.R("main");
        var dessert = TestCatalogue.R("dessert");
        return new SaveMenuCommand(MenuKey.From(starter, main, dessert), new SaveMenuRequest(starter, main, dessert, "x"));
    }

    [Fact]
    public async Task EverySavedItemsHandler_SyncsThePlanBeforeAnythingElse()
    {
        var store = new FakeSavedItemsStore();
        var caller = TestCaller.At(RoleLevel.Pro);
        var sync = new SavedItemsPlanSync(store, caller, new FixedUtcClock(Now));

        await new SaveRecipeHandler(store, new FakeOwnRecipeCards(), Catalogue(), sync, new PlanLimitsOptions()).HandleAsync(Recipe("main"), Token);
        await new RemoveSavedRecipeHandler(store, sync).HandleAsync(Recipe("main"), Token);
        await new SaveMenuHandler(store, Catalogue(), sync, new PlanLimitsOptions()).HandleAsync(Menu(), Token);
        await new RemoveSavedMenuHandler(store, sync).HandleAsync(new RemoveSavedMenuCommand(Menu().MenuId), Token);

        store.Calls.Where((call, i) => i % 2 == 0).ShouldAllBe(c => c == "SyncPlanAsync");
        store.Calls.Count(c => c == "SyncPlanAsync").ShouldBe(4);
    }

    [Fact]
    public async Task TheSync_UsesTheCallersEffectiveLevelAndTheClock()
    {
        var store = new FakeSavedItemsStore();
        var sync = new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.Premium), new FixedUtcClock(Now));

        await sync.SyncAsync(Token);

        store.LastSync.ShouldBe((TestCaller.DefaultUserId, RoleLevel.Premium, Now.UtcDateTime));
    }

    [Fact]
    public async Task AnExpiredPlan_SyncsAsUser_BecauseTheCallerLevelIsTheEffectiveOne()
    {
        // An expired Pro account's roles are read as User at sign-in: the sync sees the drop to the User level.
        var store = new FakeSavedItemsStore();
        var sync = new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.User), new FixedUtcClock(Now));

        await sync.SyncAsync(Token);

        store.LastSync!.Value.Level.ShouldBe(RoleLevel.User);
    }

    [Fact]
    public async Task AGuest_IsRefusedWith401_BeforeAnyStoreCall()
    {
        var store = new FakeSavedItemsStore();
        var sync = new SavedItemsPlanSync(store, TestCaller.Guest, new FixedUtcClock(Now));

        await Should.ThrowAsync<AccessDeniedException>(() => sync.SyncAsync(Token));
        store.Calls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.User, 1)]
    [InlineData(RoleLevel.Pro, 49)]
    [InlineData(RoleLevel.Premium, 99)]
    public async Task SaveRecipe_PassesTheTierCapToTheStore(RoleLevel level, int expectedCap)
    {
        var store = new FakeSavedItemsStore();
        var handler = new SaveRecipeHandler(store, new FakeOwnRecipeCards(), Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(level), new FixedUtcClock(Now)), new PlanLimitsOptions());

        await handler.HandleAsync(Recipe("main"), Token);

        store.LastRecipeLimit.ShouldBe(expectedCap);
    }

    [Fact]
    public async Task SaveRecipe_ForAdmin_HasNoCap()
    {
        var store = new FakeSavedItemsStore();
        var handler = new SaveRecipeHandler(store, new FakeOwnRecipeCards(), Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.Admin), new FixedUtcClock(Now)), new PlanLimitsOptions());

        await handler.HandleAsync(Recipe("main"), Token);

        store.LastRecipeLimit.ShouldBeNull();
    }

    [Fact]
    public async Task SaveRecipe_AtTheCap_Is409WithTheRecipeKind()
    {
        var store = new FakeSavedItemsStore { RecipeOutcome = SaveOutcome.LimitReached };
        var handler = new SaveRecipeHandler(store, new FakeOwnRecipeCards(), Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.User), new FixedUtcClock(Now)), new PlanLimitsOptions());

        var ex = await Should.ThrowAsync<SavedLimitReachedException>(() => handler.HandleAsync(Recipe("main"), Token));

        ex.Kind.ShouldBe(SavedItemKind.Recipe);
        ex.KindName.ShouldBe("recipe");
        ex.Limit.ShouldBe(1);
    }

    [Fact]
    public async Task SaveMenu_PassesTheMenuCapOfTheTier()
    {
        var store = new FakeSavedItemsStore();
        var handler = new SaveMenuHandler(store, Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.Pro), new FixedUtcClock(Now)), new PlanLimitsOptions());

        await handler.HandleAsync(Menu(), Token);

        store.LastMenuLimit.ShouldBe(49);
        store.LastMenu!.Theme.ShouldBe("x");
    }

    [Fact]
    public async Task SaveMenu_AtTheCap_Is409WithTheMenuKind()
    {
        var store = new FakeSavedItemsStore { MenuOutcome = SaveOutcome.LimitReached };
        var handler = new SaveMenuHandler(store, Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.User), new FixedUtcClock(Now)), new PlanLimitsOptions());

        var ex = await Should.ThrowAsync<SavedLimitReachedException>(() => handler.HandleAsync(Menu(), Token));

        ex.Kind.ShouldBe(SavedItemKind.Menu);
        ex.KindName.ShouldBe("menu");
        ex.Limit.ShouldBe(1);
    }

    [Fact]
    public async Task SaveMenu_ForSuperAdmin_HasNoCap()
    {
        var store = new FakeSavedItemsStore();
        var handler = new SaveMenuHandler(store, Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.SuperAdmin), new FixedUtcClock(Now)), new PlanLimitsOptions());

        await handler.HandleAsync(Menu(), Token);

        store.LastMenuLimit.ShouldBeNull();
    }

    [Fact]
    public async Task SaveMenu_WithAConfiguredFreeCap_UsesIt()
    {
        var store = new FakeSavedItemsStore();
        var limits = new PlanLimitsOptions { Free = new PlanTierLimits { SavedMenus = 2 } };
        var handler = new SaveMenuHandler(store, Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.User), new FixedUtcClock(Now)), limits);

        await handler.HandleAsync(Menu(), Token);

        store.LastMenuLimit.ShouldBe(2);
    }

    [Fact]
    public async Task SaveMenu_OfAMenuKeyThatIsNotTheThreeRecipes_IsRefusedBeforeTheStore()
    {
        var store = new FakeSavedItemsStore();
        var starter = TestCatalogue.R("starter");
        var main = TestCatalogue.R("main");
        var handler = new SaveMenuHandler(store, Catalogue(), new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.Pro), new FixedUtcClock(Now)), new PlanLimitsOptions());
        var unlisted = new SaveMenuCommand(TestCatalogue.R("other"), new SaveMenuRequest(starter, main, TestCatalogue.R("unlisted"), null));

        await Should.ThrowAsync<EntityNotFoundException>(() => handler.HandleAsync(unlisted, Token));
        store.LastMenu.ShouldBeNull();
    }

    [Fact]
    public async Task RemoveSaves_WorkAtAnyLevel_SoADowngradedAccountCanClearThem()
    {
        var store = new FakeSavedItemsStore();
        var sync = new SavedItemsPlanSync(store, TestCaller.At(RoleLevel.User), new FixedUtcClock(Now));

        await new RemoveSavedRecipeHandler(store, sync).HandleAsync(Recipe("main"), Token);
        await new RemoveSavedMenuHandler(store, sync).HandleAsync(new RemoveSavedMenuCommand(Menu().MenuId), Token);

        store.RemovedRecipes.ShouldBe(1);
        store.RemovedMenus.ShouldBe(1);
    }
}

/// <summary>An <see cref="ISavedItemsStore"/> that records every call, in order, and answers what the test configures.</summary>
internal sealed class FakeSavedItemsStore : ISavedItemsStore
{
    public List<string> Calls { get; } = [];

    public SaveOutcome RecipeOutcome { get; set; } = SaveOutcome.Saved;

    public SaveOutcome MenuOutcome { get; set; } = SaveOutcome.Saved;

    public (Guid UserId, RoleLevel Level, DateTime NowUtc)? LastSync { get; private set; }

    public int? LastRecipeLimit { get; private set; }

    public int? LastMenuLimit { get; private set; }

    public SavedMenuEntry? LastMenu { get; private set; }

    public int RemovedRecipes { get; private set; }

    public int RemovedMenus { get; private set; }

    public Task<SaveOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(SaveRecipeAsync));
        LastRecipeLimit = limit;
        return Task.FromResult(RecipeOutcome);
    }

    public Task<bool> RemoveRecipeAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(RemoveRecipeAsync));
        RemovedRecipes++;
        return Task.FromResult(true);
    }

    public Task<int> CountRecipesAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SaveOutcome> SaveMenuAsync(SavedMenuEntry entry, int? limit, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(SaveMenuAsync));
        LastMenuLimit = limit;
        LastMenu = entry;
        return Task.FromResult(MenuOutcome);
    }

    public Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(RemoveMenuAsync));
        RemovedMenus++;
        return Task.FromResult(true);
    }

    public Task<int> CountMenusAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> RenameMenuAsync(Guid userId, Guid menuId, string? name, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(RenameMenuAsync));
        return Task.FromResult(true);
    }

    public Task<HiddenSavedCount> HiddenCountAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PlanSyncResult> SyncPlanAsync(Guid userId, RoleLevel level, DateTime nowUtc, CancellationToken cancellationToken)
    {
        Calls.Add(nameof(SyncPlanAsync));
        LastSync = (userId, level, nowUtc);
        return Task.FromResult(PlanSyncResult.Unchanged);
    }
}
