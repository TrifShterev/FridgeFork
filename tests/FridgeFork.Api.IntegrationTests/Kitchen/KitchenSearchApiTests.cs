using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// My Kitchen search over HTTP: Cyrillic matching in the request language (<c>lang=bg</c>), the <c>kind</c> filter (cookbooks
/// only), the query bounds (2–80 characters, 400), an unknown kind (400) and a guest (401).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenSearchApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string Search(string q, string? extra = null) =>
        $"{SearchUrl}?q={Uri.EscapeDataString(q)}{(extra is null ? string.Empty : "&" + extra)}";

    [Fact]
    public async Task CyrillicQuery_MatchesTheBulgarianTitle_UnderLangBg()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);

        using var response = await App.GetAsync(Search("домат", "lang=bg"), session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var result = await TestApp.JsonAsync(response);
        var recipes = result.GetProperty("recipes").EnumerateArray().ToArray();
        recipes.Length.ShouldBe(1);
        recipes[0].GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);
        recipes[0].GetProperty("title").GetString().ShouldBe("Доматена супа");
    }

    [Fact]
    public async Task TheSameCyrillicQuery_MissesUnderLangEn()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);

        using var response = await App.GetAsync(Search("домат", "lang=en"), session.AccessToken);

        var result = await TestApp.JsonAsync(response);
        result.GetProperty("recipes").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task KindCookbooks_ReturnsOnlyCookbooks()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        await CreateMenuOkAsync(session.AccessToken, "Tomato menu", (ShoppingSeed.Soup, "main"));
        await CreateCookbookOkAsync(session.AccessToken, "Tomato shelf");

        using var response = await App.GetAsync(Search("tomato", "kind=cookbooks"), session.AccessToken);

        var result = await TestApp.JsonAsync(response);
        result.GetProperty("cookbooks").GetArrayLength().ShouldBe(1);
        result.GetProperty("cookbooks")[0].GetProperty("name").GetString().ShouldBe("Tomato shelf");
        result.GetProperty("menus").GetArrayLength().ShouldBe(0);
        result.GetProperty("recipes").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AMenuIsFound_ThroughTheTitleOfItsRecipe()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Pasta);
        await CreateMenuOkAsync(session.AccessToken, "Weeknight", (ShoppingSeed.Pasta, "main"));

        using var response = await App.GetAsync(Search("creamy", "lang=en&kind=menus"), session.AccessToken);

        var result = await TestApp.JsonAsync(response);
        result.GetProperty("menus").GetArrayLength().ShouldBe(1);
        result.GetProperty("menus")[0].GetProperty("name").GetString().ShouldBe("Weeknight");
    }

    [Fact]
    public async Task AOneCharacterQuery_IsA400()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await App.GetAsync(Search("s"), session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task AnUnknownKind_IsA400()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await App.GetAsync(Search("soup", "kind=bogus"), session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AGuest_IsRefused_401()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync(Search("soup"));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
