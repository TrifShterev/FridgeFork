using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// A menu, cookbook or planned entry can hold a recipe that is no longer listed (the catalogue index only lists public
/// recipes, so a recipe that goes back to the queue or is deleted drops out). An update keeps what the item already holds
/// and shows it as "no longer available"; a NEW target must be listed and owned by the caller, or it is a 404. The rule
/// means a pending recipe of the caller's can never enter a menu. Discarding such a recipe (<c>DELETE /me/recipes/{id}</c>)
/// keeps the menus, cookbooks and plans that held it, with the recipe unavailable.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenUnlistedTargetsApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string MenuUrl(Guid id) => $"{MenusUrl}/{id}";

    private static string CookbookUrl(Guid id) => $"{CookbooksUrl}/{id}";

    /// <summary>The menu's items as the API returns them (recipe null when the recipe is not listed).</summary>
    private static JsonElement[] ItemsOf(JsonElement menu) => menu.GetProperty("items").EnumerateArray().ToArray();

    // ---------------------------------------------------------------- custom menus

    [Fact]
    public async Task AMenuPut_KeepsARecipeThatIsNoLongerListed_ButRefusesANewUnlistedOne()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var menuId = await CreateMenuIdAsync(token, "Week", (ShoppingSeed.Soup, "starter"), (ShoppingSeed.Pasta, "main"));
        await SetVisibilityAsync(ShoppingSeed.Pasta, Visibility.Pending);
        await ReloadCatalogueAsync();

        var before = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), token));
        before.GetProperty("isComplete").GetBoolean().ShouldBeFalse("Pasta is no longer listed");
        ItemsOf(before)[1].GetProperty("recipe").ValueKind.ShouldBe(JsonValueKind.Null);

        using var kept = await App.SendAsync(
            HttpMethod.Put,
            MenuUrl(menuId),
            new { name = "Renamed week", items = Items((ShoppingSeed.Soup, "starter"), (ShoppingSeed.Pasta, "main")) },
            token);
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync(Token));
        var after = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), token));
        after.GetProperty("name").GetString().ShouldBe("Renamed week");
        var items = ItemsOf(after);
        items.Length.ShouldBe(2);
        items[1].GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Pasta);
        items[1].GetProperty("recipe").ValueKind.ShouldBe(JsonValueKind.Null);

        // A NEW recipe must be listed: Cake is saved by the caller, but not listed any more.
        await SetVisibilityAsync(ShoppingSeed.Cake, Visibility.Pending);
        await ReloadCatalogueAsync();
        using var added = await App.SendAsync(
            HttpMethod.Put,
            MenuUrl(menuId),
            new { name = "Renamed week", items = Items((ShoppingSeed.Soup, "starter"), (ShoppingSeed.Cake, "main")) },
            token);
        await added.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task APendingRecipeOfTheCallers_CannotEnterACustomMenu()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var pending = await AddOwnRecipeAsync(user.Id, "still-pending");
        await ReloadCatalogueAsync();

        using var response = await CreateMenuAsync(session.AccessToken, "Mine", (ShoppingSeed.Soup, "starter"), (pending, "main"));

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- cookbooks

    [Fact]
    public async Task ACookbookPut_KeepsAnUnavailableEntry_AndRenames()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Pasta);
        var id = (await CreateCookbookOkAsync(token, "Dinners", ("recipe", ShoppingSeed.Pasta))).GetProperty("id").GetGuid();
        await SetVisibilityAsync(ShoppingSeed.Pasta, Visibility.Pending);
        await ReloadCatalogueAsync();

        using var kept = await App.SendAsync(
            HttpMethod.Put,
            CookbookUrl(id),
            new { name = "Dinners, renamed", description = (string?)null, entries = new[] { new { kind = "recipe", id = ShoppingSeed.Pasta } } },
            token);

        kept.StatusCode.ShouldBe(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync(Token));
        var book = await TestApp.JsonAsync(await App.GetAsync(CookbookUrl(id), token));
        book.GetProperty("name").GetString().ShouldBe("Dinners, renamed");
        var entry = book.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem();
        entry.GetProperty("isAvailable").GetBoolean().ShouldBeFalse("the kept recipe is no longer listed");
    }

    // ---------------------------------------------------------------- planned entries

    [Fact]
    public async Task APlannedEntry_KeepsItsUnlistedTarget_WhenEditedOnItsOwnDay()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Pasta);
        var today = Today(App);
        var entryId = (await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Pasta)).GetProperty("id").GetGuid();
        await SetVisibilityAsync(ShoppingSeed.Pasta, Visibility.Pending);
        await ReloadCatalogueAsync();

        using var edited = await App.SendAsync(
            HttpMethod.Put,
            $"{EntriesUrl}/{entryId}",
            new { date = Iso(today), slot = "lunch", position = 0, servings = 4 },
            token);

        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync(Token));
        var plan = await PlanAsync(token, today, today);
        var planned = plan.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem();
        planned.GetProperty("slot").GetString().ShouldBe("lunch");
        planned.GetProperty("servings").GetInt32().ShouldBe(4);
        planned.GetProperty("target").GetProperty("isAvailable").GetBoolean().ShouldBeFalse();
    }

    // ---------------------------------------------------------------- discarding a recipe that sits in the kitchen

    [Fact]
    public async Task DiscardingAnOwnRecipe_KeepsTheCustomMenuCookbookAndPlan_WithTheRecipeNoLongerAvailable()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var own = await AddOwnRecipeAsync(user.Id, "own-pie", Visibility.Public);
        await ReloadCatalogueAsync();
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<FridgeFork.Application.Suggestions.Local.CatalogueIndex>().Current.RecipesById.ContainsKey(own).ShouldBeTrue("a public recipe is listed after the reload");
        }
        var menuId = await CreateMenuIdAsync(token, "Mine", (ShoppingSeed.Soup, "starter"), (own, "main"));
        var bookId = (await CreateCookbookOkAsync(token, "Mine too", ("recipe", own))).GetProperty("id").GetGuid();
        var today = Today(App);
        await AddEntryOkAsync(token, today, "dinner", "recipe", own);

        // The recipe goes back to the queue (not listed any more), then the caller discards it.
        await SetVisibilityAsync(own, Visibility.Pending);
        await ReloadCatalogueAsync();
        using var discard = await App.SendAsync(HttpMethod.Delete, $"/api/v1/me/recipes/{own}", bearer: token);
        discard.StatusCode.ShouldBe(HttpStatusCode.NoContent, await discard.Content.ReadAsStringAsync(Token));

        var menu = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), token));
        menu.GetProperty("isComplete").GetBoolean().ShouldBeFalse();
        var items = ItemsOf(menu);
        items.Length.ShouldBe(2, "the menu keeps both courses");
        items[1].GetProperty("recipeId").GetGuid().ShouldBe(own);
        items[1].GetProperty("recipe").ValueKind.ShouldBe(JsonValueKind.Null);
        items[0].GetProperty("recipe").ValueKind.ShouldNotBe(JsonValueKind.Null, "the saved soup is untouched");

        var book = await TestApp.JsonAsync(await App.GetAsync(CookbookUrl(bookId), token));
        book.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("isAvailable").GetBoolean().ShouldBeFalse();

        var plan = await PlanAsync(token, today, today);
        plan.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("target").GetProperty("isAvailable").GetBoolean().ShouldBeFalse();

        var list = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, token));
        list.GetProperty("menus").EnumerateArray().Count(m => m.GetProperty("id").GetGuid() == menuId).ShouldBe(1);
    }
}
