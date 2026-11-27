using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// A plan change over the kitchen: a Premium account that drops to User keeps its custom menus, cookbooks and planned
/// entries but sees none of them (counted in <c>hiddenCustomMenuCount</c>), is refused the cookbooks and the planner (403),
/// may still delete a hidden menu, and gets the rest back on an upgrade to Pro (the Pro cap of 3 menus applies to what
/// is visible; the plan's planner entries were never deleted).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenDowngradeApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    [Fact]
    public async Task ADowngrade_HidesMenusAndCookbooks_KeepsThePlan_AndAnUpgradeRestoresThem()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Premium);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var first = await CreateMenuIdAsync(session.AccessToken, "First", (ShoppingSeed.Soup, "main"));
        await CreateMenuIdAsync(session.AccessToken, "Second", (ShoppingSeed.Soup, "main"));
        await CreateCookbookOkAsync(session.AccessToken, "Shelf", ("recipe", ShoppingSeed.Soup));
        var today = Today(App);
        await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);

        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var free = await App.LoginAsync(user);

        var menus = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, free.AccessToken));
        menus.GetProperty("customMenuCount").GetInt32().ShouldBe(0);
        menus.GetProperty("hiddenCustomMenuCount").GetInt32().ShouldBe(2);
        menus.GetProperty("menus").EnumerateArray().Count(m => m.GetProperty("kind").GetString() == "custom").ShouldBe(0);

        using var cookbooks = await App.GetAsync(CookbooksUrl, free.AccessToken);
        cookbooks.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var planner = await App.GetAsync($"{PlanUrl}?from={Iso(today)}&to={Iso(today)}", free.AccessToken);
        planner.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await using (var db = Database.CreateDbContext())
        {
            (await db.MealPlanEntries.CountAsync(e => e.UserId == user.Id, Token)).ShouldBe(1, "the plan entry is kept while the planner is locked");
        }

        using (var delete = await App.SendAsync(HttpMethod.Delete, $"{MenusUrl}/{first}", bearer: free.AccessToken))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, "a hidden menu can still be deleted");
        }

        var afterDelete = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, free.AccessToken));
        afterDelete.GetProperty("hiddenCustomMenuCount").GetInt32().ShouldBe(1);

        // Rows hidden from Premium come back only on a plan at or above Premium (SavedItemsStore.SyncPlanAsync: a rise
        // restores the rows whose HiddenFromPlan is at or below the new level). Pro therefore keeps them hidden.
        await ChangeRoleAsync(user.Id, "pro", superAdmin.AccessToken);
        var pro = await App.LoginAsync(user);
        var stillHidden = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, pro.AccessToken));
        stillHidden.GetProperty("customMenuCount").GetInt32().ShouldBe(0);
        stillHidden.GetProperty("hiddenCustomMenuCount").GetInt32().ShouldBe(1);

        await ChangeRoleAsync(user.Id, "premium", superAdmin.AccessToken);
        var premium = await App.LoginAsync(user);

        var restored = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, premium.AccessToken));
        restored.GetProperty("customMenuCount").GetInt32().ShouldBe(1);
        restored.GetProperty("hiddenCustomMenuCount").GetInt32().ShouldBe(0);

        var shelves = await TestApp.JsonAsync(await App.GetAsync(CookbooksUrl, premium.AccessToken));
        shelves.GetProperty("count").GetInt32().ShouldBe(1);
        shelves.GetProperty("hiddenCount").GetInt32().ShouldBe(0);

        var plan = await PlanAsync(premium.AccessToken, today, today);
        plan.GetProperty("entries").GetArrayLength().ShouldBe(1);
    }
}
