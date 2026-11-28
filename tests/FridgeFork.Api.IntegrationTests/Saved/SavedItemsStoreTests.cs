using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Saved;

/// <summary>
/// <see cref="ISavedItemsStore"/> against SQL Server: the caps for recipes and menus (atomic under concurrency), the
/// idempotent saves, the un-hide of a hidden save, the visible-only reads, and every <c>SyncPlanAsync</c> transition
/// (record, drop, rise, unchanged, expiry, the Premium → Pro → Premium round trip, a missing account, the None level).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class SavedItemsStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    private SqlServerFixture Database { get; } = database;

    public async ValueTask InitializeAsync()
    {
        await Database.ResetAsync(Token);
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(Database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;
        await using var db = Database.CreateDbContext();
        await ShoppingSeed.SeedAsync(db);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- helpers

    private ISavedItemsStore Store => new SavedItemsStore(_options, TimeProvider.System);

    private async Task<Guid> NewUserAsync(string? plan = null)
    {
        await using var db = Database.CreateDbContext();
        var id = Guid.NewGuid();
        var name = id.ToString("N") + "@saved.test";
        db.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = name,
            NormalizedEmail = name.ToUpperInvariant(),
            DisplayName = "Saver",
            CreatedAt = Now,
            SavedItemsPlan = plan,
        });
        await db.SaveChangesAsync(Token);
        return id;
    }

    private static Guid MenuOf(Guid starter, Guid main, Guid dessert) => MenuKey.From(starter, main, dessert);

    private static SavedMenuEntry Entry(Guid user, Guid starter, Guid main, Guid dessert, string? theme = null) =>
        new(user, MenuOf(starter, main, dessert), starter, main, dessert, theme);

    private async Task<T> WithAdminAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private Task<int> VisibleRecipeRowsAsync(Guid user) =>
        WithAdminAsync(db => db.SavedRecipes.CountAsync(s => s.UserId == user && s.HiddenAt == null, Token));

    private Task<int> HiddenRecipeRowsAsync(Guid user) =>
        WithAdminAsync(db => db.SavedRecipes.CountAsync(s => s.UserId == user && s.HiddenAt != null, Token));

    private Task<int> HiddenMenuRowsAsync(Guid user) =>
        WithAdminAsync(db => db.SavedMenus.CountAsync(m => m.UserId == user && m.HiddenAt != null, Token));

    private Task<string?> StoredPlanAsync(Guid user) =>
        WithAdminAsync(db => db.Users.Where(u => u.Id == user).Select(u => u.SavedItemsPlan).SingleAsync(Token));

    // ---------------------------------------------------------------- the recipe cap

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ARecipeCap_LetsTheAccountSaveUpToIt_ThenRefuses(int cap)
    {
        var user = await NewUserAsync();
        var recipes = new[] { ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, ShoppingSeed.Stew };

        for (var i = 0; i < cap; i++)
        {
            (await Store.SaveRecipeAsync(user, recipes[i], cap, Token)).ShouldBe(SaveOutcome.Saved);
        }

        (await Store.SaveRecipeAsync(user, recipes[cap], cap, Token)).ShouldBe(SaveOutcome.LimitReached);
        (await Store.CountRecipesAsync(user, Token)).ShouldBe(cap);
    }

    [Fact]
    public async Task ANullCap_IsNoLimit()
    {
        var user = await NewUserAsync();

        foreach (var recipe in new[] { ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, ShoppingSeed.Stew, ShoppingSeed.HideMe })
        {
            (await Store.SaveRecipeAsync(user, recipe, null, Token)).ShouldBe(SaveOutcome.Saved);
        }

        (await Store.CountRecipesAsync(user, Token)).ShouldBe(5);
    }

    [Fact]
    public async Task ReSavingAVisibleRecipe_AtOrOverTheCap_IsAlreadySaved_AndNotCounted()
    {
        var user = await NewUserAsync();
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token);

        (await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token)).ShouldBe(SaveOutcome.AlreadySaved);
        (await Store.CountRecipesAsync(user, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AtTheCap_ASecondRecipeIsRefused_AndWritesNothing()
    {
        var user = await NewUserAsync();
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token);

        (await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 1, Token)).ShouldBe(SaveOutcome.LimitReached);
        (await VisibleRecipeRowsAsync(user)).ShouldBe(1);
    }

    [Fact]
    public async Task ConcurrentSavesAtCapOne_OneWins_TheOthersAreRefused()
    {
        var user = await NewUserAsync();
        var recipes = new[] { ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, ShoppingSeed.Stew, ShoppingSeed.HideMe };

        var outcomes = await Task.WhenAll(recipes.Select(r => Store.SaveRecipeAsync(user, r, 1, Token)));

        outcomes.Count(o => o == SaveOutcome.Saved).ShouldBe(1);
        outcomes.Count(o => o == SaveOutcome.LimitReached).ShouldBe(4);
        (await VisibleRecipeRowsAsync(user)).ShouldBe(1, "never over the cap");
    }

    [Fact]
    public async Task ConcurrentSavesOfTheSameRecipe_EndWithOneRow_AndNeitherFails()
    {
        var user = await NewUserAsync();

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token)));

        outcomes.Count(o => o == SaveOutcome.Saved).ShouldBe(1);
        outcomes.Count(o => o == SaveOutcome.AlreadySaved).ShouldBe(3);
        (await VisibleRecipeRowsAsync(user)).ShouldBe(1);
    }

    [Fact]
    public async Task RemovingASavedRecipe_IsIdempotent()
    {
        var user = await NewUserAsync();
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);

        (await Store.RemoveRecipeAsync(user, ShoppingSeed.Soup, Token)).ShouldBeTrue();
        (await Store.RemoveRecipeAsync(user, ShoppingSeed.Soup, Token)).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the menu cap

    [Fact]
    public async Task AMenuCap_OfOne_RefusesTheSecondMenu()
    {
        var user = await NewUserAsync();
        (await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake), 1, Token)).ShouldBe(SaveOutcome.Saved);

        (await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Stew, ShoppingSeed.Pasta, ShoppingSeed.Cake), 1, Token)).ShouldBe(SaveOutcome.LimitReached);
        (await Store.CountMenusAsync(user, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AMenuCap_OfThree_AllowsThreeMenus()
    {
        var user = await NewUserAsync();
        var menus = new[]
        {
            Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake),
            Entry(user, ShoppingSeed.Stew, ShoppingSeed.Pasta, ShoppingSeed.Cake),
            Entry(user, ShoppingSeed.Soup, ShoppingSeed.Stew, ShoppingSeed.Cake),
            Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew),
        };

        var outcomes = new List<SaveOutcome>();
        foreach (var menu in menus)
        {
            outcomes.Add(await Store.SaveMenuAsync(menu, 3, Token));
        }

        outcomes.ShouldBe([SaveOutcome.Saved, SaveOutcome.Saved, SaveOutcome.Saved, SaveOutcome.LimitReached]);
    }

    [Fact]
    public async Task ReSavingAMenu_AtTheCap_IsAlreadySaved_AndKeepsItsFirstThemeAndDate()
    {
        var user = await NewUserAsync();
        var entry = Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, theme: "italian");
        await Store.SaveMenuAsync(entry, 1, Token);
        var first = await WithAdminAsync(db => db.SavedMenus.SingleAsync(m => m.UserId == user, Token));

        var again = await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, theme: "bulgarian"), 1, Token);

        again.ShouldBe(SaveOutcome.AlreadySaved);
        var stored = await WithAdminAsync(db => db.SavedMenus.SingleAsync(m => m.UserId == user, Token));
        stored.Theme.ShouldBe("italian");
        stored.SavedAt.ShouldBe(first.SavedAt);
    }

    [Fact]
    public async Task ConcurrentMenuSavesAtCapOne_OneWins()
    {
        var user = await NewUserAsync();
        var menus = new[]
        {
            Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake),
            Entry(user, ShoppingSeed.Stew, ShoppingSeed.Pasta, ShoppingSeed.Cake),
            Entry(user, ShoppingSeed.Soup, ShoppingSeed.Stew, ShoppingSeed.Cake),
        };

        var outcomes = await Task.WhenAll(menus.Select(m => Store.SaveMenuAsync(m, 1, Token)));

        outcomes.Count(o => o == SaveOutcome.Saved).ShouldBe(1);
        outcomes.Count(o => o == SaveOutcome.LimitReached).ShouldBe(2);
        (await Store.CountMenusAsync(user, Token)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- hidden saves

    [Fact]
    public async Task AHiddenRecipe_IsNotCounted_AndCanBeUnHiddenWithinTheCap_KeepingItsDate()
    {
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);
        var savedAt = await WithAdminAsync(db => db.SavedRecipes.SingleAsync(s => s.UserId == user, Token));
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);
        (await Store.CountRecipesAsync(user, Token)).ShouldBe(0, "a hidden save does not count toward the cap");

        var resaved = await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token);

        resaved.ShouldBe(SaveOutcome.Saved, "the hidden row comes back when there is room");
        var row = await WithAdminAsync(db => db.SavedRecipes.AsNoTracking().SingleAsync(s => s.UserId == user, Token));
        row.HiddenAt.ShouldBeNull();
        row.HiddenFromPlan.ShouldBeNull();
        row.SavedAt.ShouldBe(savedAt.SavedAt);
    }

    [Fact]
    public async Task AHiddenRecipe_AtAFullCap_StaysRefused()
    {
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 1, Token);

        (await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token)).ShouldBe(SaveOutcome.LimitReached);
    }

    [Fact]
    public async Task AHiddenMenu_ComesBackWithItsThemeAndDate()
    {
        var user = await NewUserAsync("Pro");
        var entry = Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, theme: "italian");
        await Store.SaveMenuAsync(entry, 3, Token);
        var before = await WithAdminAsync(db => db.SavedMenus.AsNoTracking().SingleAsync(m => m.UserId == user, Token));
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);

        (await Store.SaveMenuAsync(entry, 1, Token)).ShouldBe(SaveOutcome.Saved);

        var after = await WithAdminAsync(db => db.SavedMenus.AsNoTracking().SingleAsync(m => m.UserId == user, Token));
        after.HiddenAt.ShouldBeNull();
        after.Theme.ShouldBe("italian");
        after.SavedAt.ShouldBe(before.SavedAt);
    }

    [Fact]
    public async Task RemovingAHiddenSave_Works()
    {
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);

        (await Store.RemoveRecipeAsync(user, ShoppingSeed.Soup, Token)).ShouldBeTrue();
        (await HiddenRecipeRowsAsync(user)).ShouldBe(0);
    }

    [Fact]
    public async Task ListAndCounts_ReadVisibleRowsOnly_AndHiddenCountReadsTheHidden()
    {
        var user = await NewUserAsync("Premium");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 99, Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 99, Token);
        await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake), 99, Token);
        await Store.SyncPlanAsync(user, RoleLevel.Pro, Now.AddDays(1), Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Cake, 3, Token);

        var listed = await Store.ListAsync(user, Token);
        var hidden = await Store.HiddenCountAsync(user, Token);

        listed.Recipes.Select(r => r.RecipeId).ShouldBe([ShoppingSeed.Cake]);
        listed.Menus.ShouldBeEmpty();
        (await Store.CountRecipesAsync(user, Token)).ShouldBe(1);
        (await Store.CountMenusAsync(user, Token)).ShouldBe(0);
        hidden.ShouldBe(new HiddenSavedCount(Recipes: 2, Menus: 1));
        hidden.Total.ShouldBe(3);
    }

    // ---------------------------------------------------------------- the plan transitions

    [Fact]
    public async Task TheFirstSync_RecordsThePlan_AndHidesNothing()
    {
        var user = await NewUserAsync();
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 99, Token);

        var result = await Store.SyncPlanAsync(user, RoleLevel.Pro, Now, Token);

        result.ShouldBe(new PlanSyncResult(PlanSyncKind.Recorded, 0, 0));
        (await StoredPlanAsync(user)).ShouldBe("Pro");
        (await VisibleRecipeRowsAsync(user)).ShouldBe(1);
    }

    [Fact]
    public async Task TheSamePlanAgain_IsUnchanged()
    {
        var user = await NewUserAsync("Pro");

        (await Store.SyncPlanAsync(user, RoleLevel.Pro, Now, Token)).Kind.ShouldBe(PlanSyncKind.Unchanged);
    }

    [Fact]
    public async Task ADrop_HidesEveryVisibleSave_FromTheStoredPlan()
    {
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 3, Token);
        await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake), 3, Token);

        var result = await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddMinutes(10), Token);

        result.ShouldBe(new PlanSyncResult(PlanSyncKind.Hidden, 2, 1));
        (await StoredPlanAsync(user)).ShouldBe("User");
        var recipe = await WithAdminAsync(db => db.SavedRecipes.AsNoTracking().FirstAsync(s => s.UserId == user, Token));
        recipe.HiddenAt.ShouldBe(Now.AddMinutes(10));
        recipe.HiddenFromPlan.ShouldBe("Pro");
    }

    [Fact]
    public async Task ARise_RestoresTheSavesHiddenFromAPlanAtOrBelowTheNewOne()
    {
        var user = await NewUserAsync("User");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 1, Token);
        await Store.SyncPlanAsync(user, RoleLevel.Pro, Now, Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 3, Token);
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddMinutes(1), Token);

        var restore = await Store.SyncPlanAsync(user, RoleLevel.Pro, Now.AddMinutes(2), Token);

        restore.ShouldBe(new PlanSyncResult(PlanSyncKind.Restored, 2, 0));
        (await HiddenRecipeRowsAsync(user)).ShouldBe(0);
        (await StoredPlanAsync(user)).ShouldBe("Pro");
    }

    [Fact]
    public async Task ARise_WithNothingHidden_IsRestoredWithZeroRows()
    {
        var user = await NewUserAsync("User");

        var result = await Store.SyncPlanAsync(user, RoleLevel.Pro, Now, Token);

        result.ShouldBe(new PlanSyncResult(PlanSyncKind.Restored, 0, 0));
        (await StoredPlanAsync(user)).ShouldBe("Pro");
    }

    [Fact]
    public async Task PremiumToProToPremium_RestoresThePremiumSaves_OnlyWhenBackOnPremium()
    {
        var user = await NewUserAsync("Premium");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 99, Token);
        await Store.SaveRecipeAsync(user, ShoppingSeed.Pasta, 99, Token);

        (await Store.SyncPlanAsync(user, RoleLevel.Pro, Now.AddDays(1), Token)).ShouldBe(new PlanSyncResult(PlanSyncKind.Hidden, 2, 0));
        (await Store.SyncPlanAsync(user, RoleLevel.Pro, Now.AddDays(1), Token)).Kind.ShouldBe(PlanSyncKind.Unchanged);
        (await HiddenRecipeRowsAsync(user)).ShouldBe(2);

        (await Store.SyncPlanAsync(user, RoleLevel.Premium, Now.AddDays(2), Token)).ShouldBe(new PlanSyncResult(PlanSyncKind.Restored, 2, 0));
        (await HiddenRecipeRowsAsync(user)).ShouldBe(0);
    }

    [Fact]
    public async Task PremiumToUserToPro_KeepsThePremiumSavesHidden()
    {
        var user = await NewUserAsync("Premium");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 99, Token);
        await Store.SaveMenuAsync(Entry(user, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake), 99, Token);
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);

        var toPro = await Store.SyncPlanAsync(user, RoleLevel.Pro, Now.AddDays(2), Token);

        toPro.ShouldBe(new PlanSyncResult(PlanSyncKind.Restored, 0, 0), "Premium saves do not come back at Pro");
        (await HiddenRecipeRowsAsync(user)).ShouldBe(1);
        (await HiddenMenuRowsAsync(user)).ShouldBe(1);
        (await Store.HiddenCountAsync(user, Token)).ShouldBe(new HiddenSavedCount(1, 1));
    }

    [Fact]
    public async Task ADropAgain_KeepsTheOriginalHideDateAndPlan()
    {
        var user = await NewUserAsync("Premium");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 99, Token);
        await Store.SyncPlanAsync(user, RoleLevel.Pro, Now, Token);
        await Store.SyncPlanAsync(user, RoleLevel.User, Now.AddDays(1), Token);

        var row = await WithAdminAsync(db => db.SavedRecipes.AsNoTracking().SingleAsync(s => s.UserId == user, Token));
        row.HiddenAt.ShouldBe(Now, "the first hide keeps its date");
        row.HiddenFromPlan.ShouldBe("Premium", "the plan the save was hidden from is the one it came back to");
    }

    [Fact]
    public async Task AnExpiredPlan_IsADropToUser_ViaTheEffectiveLevel()
    {
        // The sync is called with the effective level of the caller: an expired Pro account is User.
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);

        var result = await Store.SyncPlanAsync(user, RoleLevel.User, Now, Token);

        result.Kind.ShouldBe(PlanSyncKind.Hidden);
        result.Recipes.ShouldBe(1);
    }

    [Fact]
    public async Task AMissingAccount_WritesNothing_AndIsUnchanged()
    {
        var result = await Store.SyncPlanAsync(Guid.NewGuid(), RoleLevel.Pro, Now, Token);

        result.ShouldBe(PlanSyncResult.Unchanged);
    }

    [Fact]
    public async Task ANoneLevel_IsRefused()
    {
        var user = await NewUserAsync();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => Store.SyncPlanAsync(user, RoleLevel.None, Now, Token));
    }

    [Fact]
    public async Task ASyncNeverTouchesAnotherUsersSaves()
    {
        var mine = await NewUserAsync("Pro");
        var other = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(other, ShoppingSeed.Soup, 3, Token);

        await Store.SyncPlanAsync(mine, RoleLevel.User, Now, Token);

        (await HiddenRecipeRowsAsync(other)).ShouldBe(0);
        (await VisibleRecipeRowsAsync(other)).ShouldBe(1);
    }

    [Fact]
    public async Task ConcurrentSyncs_HideOnce()
    {
        var user = await NewUserAsync("Pro");
        await Store.SaveRecipeAsync(user, ShoppingSeed.Soup, 3, Token);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Store.SyncPlanAsync(user, RoleLevel.User, Now, Token)));

        results.Count(r => r.Kind == PlanSyncKind.Hidden).ShouldBe(1);
        results.Count(r => r.Kind == PlanSyncKind.Unchanged).ShouldBe(3);
    }
}
