using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// Custom menus and saved-menu names over HTTP: the create and the courses in order, the plan gate (Free 403), the cap
/// (Pro: 3, 409 <c>saved-limit-reached</c> with <c>kind</c> = <c>customMenu</c>), concurrent creates that never exceed the
/// cap, the replace and its <c>updatedAt</c>, another user's menu (404 for read and edit), a recipe only someone else saved
/// (404), the rename of a saved menu (<c>PATCH</c>, null clears), and the cascade of a menu's delete into cookbooks and plan.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenMenusApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string MenuUrl(Guid id) => $"{MenusUrl}/{id}";

    [Fact]
    public async Task AProMenu_IsCreatedWithItsCoursesInOrder()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        var menu = await CreateMenuOkAsync(
            session.AccessToken,
            "Sunday",
            (ShoppingSeed.Soup, "starter"),
            (ShoppingSeed.Pasta, "main"),
            (ShoppingSeed.Cake, "dessert"));

        menu.GetProperty("kind").GetString().ShouldBe("custom");
        menu.GetProperty("name").GetString().ShouldBe("Sunday");
        menu.GetProperty("isComplete").GetBoolean().ShouldBeTrue();
        menu.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("course").GetString()).ShouldBe(["starter", "main", "dessert"]);
        menu.GetProperty("items")[0].GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);
    }

    [Fact]
    public async Task AFreeAccount_CannotCreateAMenu_403FeatureRequiresPro_WithNoSnapMyFridgeHint()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await CreateMenuAsync(session.AccessToken, "Nope", (ShoppingSeed.Soup, "main"));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
        problem.GetProperty("detail").GetString()!.ShouldNotContain("SnapMyFridge");
    }

    [Fact]
    public async Task AFreeAccount_CanStillListItsSavedMenus()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        using var response = await App.GetAsync(MenusUrl, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var list = await TestApp.JsonAsync(response);
        list.GetProperty("savedMenuCount").GetInt32().ShouldBe(1);
        list.GetProperty("customMenuLimit").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AProAccount_HasThreeCustomMenus_AndTheFourthIs409WithTheCustomMenuKind()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        for (var i = 0; i < 3; i++)
        {
            await CreateMenuOkAsync(session.AccessToken, $"Menu {i}", (ShoppingSeed.Soup, "main"));
        }

        using var fourth = await CreateMenuAsync(session.AccessToken, "Menu 4", (ShoppingSeed.Soup, "main"));

        var problem = await fourth.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("customMenu");
        problem.GetProperty("limit").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task ConcurrentCreates_NeverGoOverTheCap()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(i => CreateMenuAsync(session.AccessToken, $"Race {i}", (ShoppingSeed.Soup, "main"))));
        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(3);
            responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(3);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        var list = await TestApp.JsonAsync(await App.GetAsync(MenusUrl, session.AccessToken));
        list.GetProperty("customMenuCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task Put_ReplacesTheCoursesInOrder_AndBumpsUpdatedAt()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta);
        var created = await CreateMenuOkAsync(session.AccessToken, "First", (ShoppingSeed.Soup, "starter"), (ShoppingSeed.Pasta, "main"));
        var id = created.GetProperty("id").GetGuid();

        // The store stamps UpdatedAt from the injected clock; a short real wait makes the new stamp strictly later.
        await Task.Delay(TimeSpan.FromMilliseconds(50), Token);
        using var put = await App.SendAsync(
            HttpMethod.Put,
            MenuUrl(id),
            new { name = "Reversed", items = Items((ShoppingSeed.Pasta, "main"), (ShoppingSeed.Soup, "starter")) },
            session.AccessToken);

        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        var updated = await TestApp.JsonAsync(put);
        updated.GetProperty("name").GetString().ShouldBe("Reversed");
        updated.GetProperty("items")[0].GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Pasta);
        updated.GetProperty("updatedAt").GetDateTimeOffset().ShouldBeGreaterThan(created.GetProperty("updatedAt").GetDateTimeOffset());

        var read = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(id), session.AccessToken));
        read.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("course").GetString()).ShouldBe(["main", "starter"]);
    }

    [Fact]
    public async Task AnotherUsersMenu_IsNotFoundForReadOrEdit_AndDeleteChangesNothing()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, other) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(owner.AccessToken, ShoppingSeed.Soup);
        var id = await CreateMenuIdAsync(owner.AccessToken, "Mine", (ShoppingSeed.Soup, "main"));

        using var read = await App.GetAsync(MenuUrl(id), other.AccessToken);
        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var edit = await App.SendAsync(HttpMethod.Put, MenuUrl(id), new { name = "Stolen", items = Items((ShoppingSeed.Soup, "main")) }, other.AccessToken);
        edit.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var delete = await App.SendAsync(HttpMethod.Delete, MenuUrl(id), bearer: other.AccessToken);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var stillThere = await App.GetAsync(MenuUrl(id), owner.AccessToken);
        stillThere.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(stillThere)).GetProperty("name").GetString().ShouldBe("Mine");
    }

    [Fact]
    public async Task ARecipeSavedOnlyByAnotherUser_IsNotFoundInMyMenu()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, me) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(owner.AccessToken, ShoppingSeed.Soup);

        using var response = await CreateMenuAsync(me.AccessToken, "Borrowed", (ShoppingSeed.Soup, "main"));

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AnUnsavedRecipe_IsNotFoundInMyMenu()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await CreateMenuAsync(session.AccessToken, "Unsaved", (ShoppingSeed.Stew, "main"));

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task ASavedMenu_CanBeReadByItsMenuId_AndRenamed_ThenTheNameClears()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var menuId = MenuKey.From(ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        var read = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), session.AccessToken));
        read.GetProperty("kind").GetString().ShouldBe("generated");
        read.GetProperty("name").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);

        using (var rename = await App.SendAsync(HttpMethod.Patch, $"/api/v1/me/saved-menus/{menuId}", new { name = "Winter" }, session.AccessToken))
        {
            rename.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var renamed = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), session.AccessToken));
        renamed.GetProperty("name").GetString().ShouldBe("Winter");

        using (var clear = await App.SendAsync(HttpMethod.Patch, $"/api/v1/me/saved-menus/{menuId}", new { name = (string?)null }, session.AccessToken))
        {
            clear.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var cleared = await TestApp.JsonAsync(await App.GetAsync(MenuUrl(menuId), session.AccessToken));
        cleared.GetProperty("name").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task RenamingAnotherUsersSavedMenu_OrAnUnknownOne_IsNotFound()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.User);
        var (_, other) = await SignedInAsync(RoleLevel.User);
        await SaveMenuAsync(owner.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var menuId = MenuKey.From(ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        using var foreign = await App.SendAsync(HttpMethod.Patch, $"/api/v1/me/saved-menus/{menuId}", new { name = "Hijack" }, other.AccessToken);
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var unknown = await App.SendAsync(HttpMethod.Patch, $"/api/v1/me/saved-menus/{Guid.NewGuid()}", new { name = "Ghost" }, owner.AccessToken);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeletingACustomMenu_RemovesTheCookbookAndPlanEntriesThatPointAtIt()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var menuId = await CreateMenuIdAsync(session.AccessToken, "Doomed", (ShoppingSeed.Soup, "main"));
        var cookbook = await CreateCookbookOkAsync(session.AccessToken, "Shelf", ("customMenu", menuId));
        var today = Today(App);
        await AddEntryOkAsync(session.AccessToken, today, "dinner", "customMenu", menuId);

        using var delete = await App.SendAsync(HttpMethod.Delete, MenuUrl(menuId), bearer: session.AccessToken);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var gone = await App.GetAsync(MenuUrl(menuId), session.AccessToken);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var shelf = await TestApp.JsonAsync(await App.GetAsync(
            $"{CookbooksUrl}/{cookbook.GetProperty("id").GetGuid()}", session.AccessToken));
        shelf.GetProperty("entries").GetArrayLength().ShouldBe(0);

        var plan = await PlanAsync(session.AccessToken, today, today);
        plan.GetProperty("entries").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_IsRefused_401()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync(MenusUrl);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
