using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.Kitchen;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The shopping list with the caller's own recipes: an approved Private recipe (not in the catalogue index) is added by
/// its id from missing mode, shown with its title, previewed, pushed from the meal planner at its base servings; another
/// user's private recipe is 404 on the add; an author's deleted recipe stays on the list with no title. The own recipe is
/// submitted and approved through the real routes.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListOwnRecipeApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private const string MeRecipes = "/api/v1/me/recipes";
    private const string AdminSubmissions = "/api/v1/admin/submissions";
    private const string AdminRecipes = "/api/v1/admin/recipes";
    private const string ListUrl = "/api/v1/me/shopping-list";
    private const string Preview = "/api/v1/me/shopping-list/preview";

    private const string PrivateTitle = "Lemon soup private";

    /// <summary>A one-ingredient English recipe: 300 g of tomato for <c>baseServings</c> 2.</summary>
    private static object Body(string title, string visibility) => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility,
    };

    private async Task<(string Id, string Slug)> SubmitAsync(string bearer, string title, string visibility)
    {
        using var response = await App.PostAsync(MeRecipes, Body(title, visibility), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return (json.GetProperty("id").GetString()!, json.GetProperty("slug").GetString()!);
    }

    private async Task ApproveAsync(string adminBearer, string id)
    {
        using var read = await App.GetAsync($"{AdminRecipes}/{id}", adminBearer);
        read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Token));
        var etag = (await TestApp.JsonAsync(read)).GetProperty("etag").GetString()!;

        using var response = await App.SendAsync(
            HttpMethod.Post,
            $"{AdminSubmissions}/{id}/approve",
            bearer: adminBearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Submits a recipe and has an admin approve it (the author's own approved recipe).</summary>
    private async Task<(string Id, string Slug)> ApprovedAsync(ApiSession author, ApiSession admin, string title, string visibility)
    {
        var (id, slug) = await SubmitAsync(author.AccessToken, title, visibility);
        await ApproveAsync(admin.AccessToken, id);
        return (id, slug);
    }

    private static JsonElement SourceOf(JsonElement list, Guid productId, string recipeId) =>
        list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("productId").GetGuid() == productId)
            .GetProperty("sources").EnumerateArray()
            .Single(s => s.GetProperty("recipeId").GetString() == recipeId);

    private async Task<JsonElement> ListOkAsync(string bearer)
    {
        using var response = await App.GetAsync($"{ListUrl}?lang=en", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    [Fact]
    public async Task AnApprovedPrivateRecipe_IsAddedByItsId_ShownWithItsTitleAndSlug_AndPreviewed()
    {
        await StartSeededAsync();
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, slug) = await ApprovedAsync(author, admin, PrivateTitle, "private");

        using var add = await App.PostAsync(ListUrl + "/items", new { recipeIds = new[] { id } }, author.AccessToken);
        add.StatusCode.ShouldBe(HttpStatusCode.OK, await add.Content.ReadAsStringAsync(Token));
        var added = await TestApp.JsonAsync(add);
        added.GetProperty("added").GetInt32().ShouldBe(1, "the own recipe's tomato line goes on the list");

        var list = await ListOkAsync(author.AccessToken);
        var source = SourceOf(list, ShoppingSeed.Tomato, id);
        source.GetProperty("slug").GetString().ShouldBe(slug);
        source.GetProperty("title").GetString().ShouldBe(PrivateTitle);
        source.GetProperty("baseServings").GetInt32().ShouldBe(2);

        using var preview = await App.GetAsync($"{Preview}?recipeId={id}&servings=4&lang=en", author.AccessToken);
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(preview);
        json.GetProperty("baseServings").GetInt32().ShouldBe(2);
        json.GetProperty("servings").GetInt32().ShouldBe(4);
        var tomato = json.GetProperty("items").EnumerateArray().Single();
        tomato.GetProperty("productId").GetGuid().ShouldBe(ShoppingSeed.Tomato);
        tomato.GetProperty("need")[0].GetProperty("amount").GetDecimal().ShouldBe(600m);
    }

    [Fact]
    public async Task AnotherUsersPrivateRecipe_Is404_OnTheAdd()
    {
        await StartSeededAsync();
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (_, other) = await SignedInAsync(RoleLevel.User);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await ApprovedAsync(author, admin, PrivateTitle, "private");

        using var add = await App.PostAsync(ListUrl + "/items", new { recipeIds = new[] { id } }, other.AccessToken);

        add.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ListOkAsync(other.AccessToken)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AnApprovedOwnRecipeThatWasDeleted_StaysOnTheList_WithNoTitleOrSlug()
    {
        // An approved recipe cannot be deleted by its author (409 recipe-not-editable): an admin removes it.
        await StartSeededAsync();
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await ApprovedAsync(author, admin, PrivateTitle, "private");
        using (var add = await App.PostAsync(ListUrl + "/items", new { recipeIds = new[] { id } }, author.AccessToken))
        {
            add.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var read = await App.GetAsync($"{AdminRecipes}/{id}", admin.AccessToken))
        {
            read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Token));
            var etag = (await TestApp.JsonAsync(read)).GetProperty("etag").GetString()!;
            using var delete = await App.SendAsync(
                HttpMethod.Delete,
                $"{AdminRecipes}/{id}",
                bearer: admin.AccessToken,
                headers: new Dictionary<string, string> { ["If-Match"] = etag });
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, await delete.Content.ReadAsStringAsync(Token));
        }

        var list = await ListOkAsync(author.AccessToken);
        var source = SourceOf(list, ShoppingSeed.Tomato, id);
        source.GetProperty("slug").ValueKind.ShouldBe(JsonValueKind.Null);
        source.GetProperty("title").ValueKind.ShouldBe(JsonValueKind.Null);
        list.GetProperty("totalCount").GetInt32().ShouldBe(1, "the item stays until the user removes it");
    }

    [Fact]
    public async Task AnOwnPrivateRecipeInTheMealPlanner_IsPushedAtItsBaseServings()
    {
        await StartSeededAsync();
        var (_, planner) = await SignedInAsync(RoleLevel.Pro);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await ApprovedAsync(planner, admin, PrivateTitle, "private");
        var today = Today(App);
        await AddEntryOkAsync(planner.AccessToken, today, "dinner", "recipe", Guid.Parse(id));

        using var push = await App.PostAsync(PushUrl, new { from = Iso(today), to = Iso(today) }, planner.AccessToken);
        push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Token));
        var pushed = await TestApp.JsonAsync(push);
        pushed.GetProperty("recipeCount").GetInt32().ShouldBe(1);
        pushed.GetProperty("added").GetInt32().ShouldBe(1);

        var source = SourceOf(await ListOkAsync(planner.AccessToken), ShoppingSeed.Tomato, id);
        source.GetProperty("servings").GetInt32().ShouldBe(2, "a recipe new to the list starts at its base servings");
        source.GetProperty("quantities")[0].GetProperty("amount").GetDecimal().ShouldBe(300m);
    }

    [Fact]
    public async Task TheMealPlannerPush_OfAnIndexedRecipe_CountsThePartlyCoveredProducts()
    {
        await StartSeededAsync();
        var (_, planner) = await SignedInAsync(RoleLevel.Pro);
        using (var fridge = await App.PostAsync("/api/v1/me/fridge/items", new { items = new[] { new { productId = ShoppingSeed.Egg, quantity = new { unit = "piece", amount = 1 } } } }, planner.AccessToken))
        {
            fridge.StatusCode.ShouldBe(HttpStatusCode.OK, await fridge.Content.ReadAsStringAsync(Token));
        }

        // A planner entry needs the recipe in My Kitchen first (the planner refuses a recipe the user has not saved).
        await SaveRecipesAsync(planner.AccessToken, ShoppingSeed.Cake);
        var today = Today(App);
        await AddEntryOkAsync(planner.AccessToken, today, "dinner", "recipe", ShoppingSeed.Cake);

        using var push = await App.PostAsync(PushUrl, new { from = Iso(today), to = Iso(today) }, planner.AccessToken);
        push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Token));
        var pushed = await TestApp.JsonAsync(push);

        pushed.GetProperty("added").GetInt32().ShouldBe(3, "flour, egg and milk");
        pushed.GetProperty("inFridgeCount").GetInt32().ShouldBe(0);
        pushed.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(1);
    }
}
