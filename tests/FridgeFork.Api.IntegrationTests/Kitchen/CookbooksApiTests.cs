using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// Cookbooks over HTTP: the plan gate (Free 403 with <c>feature-requires-pro</c>), the entries resolved to recipe and menu
/// cards in order, the cap (Pro: 2, 409 <c>saved-limit-reached</c> with <c>kind</c> = <c>cookbook</c>), ownership of every
/// entry (404), duplicate entries (400), a replace, and a delete that keeps the recipes and menus it held.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CookbooksApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string CookbookUrl(Guid id) => $"{CookbooksUrl}/{id}";

    [Fact]
    public async Task AFreeAccount_IsRefusedTheCookbooks_403()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var list = await App.GetAsync(CookbooksUrl, session.AccessToken);
        var listProblem = await list.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        listProblem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");

        using var create = await CreateCookbookAsync(session.AccessToken, "Shelf");
        var createProblem = await create.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        createProblem.GetProperty("detail").GetString()!.ShouldNotContain("SnapMyFridge");
    }

    [Fact]
    public async Task AProCookbook_ResolvesItsRecipesAndMenus_InOrder()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var menuId = await CreateMenuIdAsync(session.AccessToken, "Lunch", (ShoppingSeed.Soup, "main"));

        var book = await CreateCookbookOkAsync(
            session.AccessToken,
            "Weeknights",
            ("recipe", ShoppingSeed.Soup),
            ("customMenu", menuId));

        var entries = book.GetProperty("entries");
        entries.GetArrayLength().ShouldBe(2);
        entries[0].GetProperty("kind").GetString().ShouldBe("recipe");
        entries[0].GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
        entries[0].GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);
        entries[1].GetProperty("kind").GetString().ShouldBe("customMenu");
        entries[1].GetProperty("menu").GetProperty("id").GetGuid().ShouldBe(menuId);
    }

    [Fact]
    public async Task AProAccount_HasTwoCookbooks_AndTheThirdIs409WithTheCookbookKind()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await CreateCookbookOkAsync(session.AccessToken, "One");
        await CreateCookbookOkAsync(session.AccessToken, "Two");

        using var third = await CreateCookbookAsync(session.AccessToken, "Three");

        var problem = await third.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("cookbook");
        problem.GetProperty("limit").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task AnEntry_ThatIsNotMine_IsNotFound()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var unsaved = await CreateCookbookAsync(session.AccessToken, "Unsaved", null, ("recipe", ShoppingSeed.Stew));

        await unsaved.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AMenuOfAnotherUser_IsNotFoundInMyCookbook()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, me) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(owner.AccessToken, ShoppingSeed.Soup);
        var theirs = await CreateMenuIdAsync(owner.AccessToken, "Theirs", (ShoppingSeed.Soup, "main"));

        using var response = await CreateCookbookAsync(me.AccessToken, "Borrowed", null, ("customMenu", theirs));

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task ADuplicateEntry_IsA400()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);

        using var response = await CreateCookbookAsync(session.AccessToken, "Twice", null, ("recipe", ShoppingSeed.Soup), ("recipe", ShoppingSeed.Soup));

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task APut_ReplacesTheNameAndTheEntries()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta);
        var book = await CreateCookbookOkAsync(session.AccessToken, "Old", ("recipe", ShoppingSeed.Soup));
        var id = book.GetProperty("id").GetGuid();

        using var put = await App.SendAsync(
            HttpMethod.Put,
            CookbookUrl(id),
            new { name = "New", description = "Two dishes", entries = new[] { new { kind = "recipe", id = ShoppingSeed.Pasta } } },
            session.AccessToken);

        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        var updated = await TestApp.JsonAsync(put);
        updated.GetProperty("name").GetString().ShouldBe("New");
        updated.GetProperty("description").GetString().ShouldBe("Two dishes");
        updated.GetProperty("entries").GetArrayLength().ShouldBe(1);
        updated.GetProperty("entries")[0].GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Pasta);
    }

    [Fact]
    public async Task ADelete_RemovesTheBook_ButNotTheRecipesItHeld()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var book = await CreateCookbookOkAsync(session.AccessToken, "Gone", ("recipe", ShoppingSeed.Soup));
        var id = book.GetProperty("id").GetGuid();

        using var delete = await App.SendAsync(HttpMethod.Delete, CookbookUrl(id), bearer: session.AccessToken);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var gone = await App.GetAsync(CookbookUrl(id), session.AccessToken);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var dashboard = await DashboardAsync(session.AccessToken);
        dashboard.GetProperty("savedRecipeCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AnotherUsersCookbook_IsNotFound()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, other) = await SignedInAsync(RoleLevel.Pro);
        var book = await CreateCookbookOkAsync(owner.AccessToken, "Private");
        var id = book.GetProperty("id").GetGuid();

        using var read = await App.GetAsync(CookbookUrl(id), other.AccessToken);
        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var edit = await App.SendAsync(HttpMethod.Put, CookbookUrl(id), new { name = "Hijacked", entries = Array.Empty<object>() }, other.AccessToken);
        edit.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<System.Text.Json.JsonElement> DashboardAsync(string bearer)
    {
        using var response = await App.GetAsync(DashboardUrl, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await TestApp.JsonAsync(response);
    }
}
