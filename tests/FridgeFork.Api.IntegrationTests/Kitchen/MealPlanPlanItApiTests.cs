using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// "Plan it!" on the recipe page: planning a recipe needs no save (any listed catalogue recipe, or the caller's own approved
/// recipe; another user's private recipe and another user's menus are 404), and an entry has an optional time of day
/// (<c>HH:mm:ss</c>, whole minutes) that round-trips through add, list, get and put, sorts timed-before-untimed inside a day
/// and slot, feeds the shopping list for unsaved recipes, and appears in the data export.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class MealPlanPlanItApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string EntryUrl(Guid id) => $"{EntriesUrl}/{id}";

    private Task<HttpResponseMessage> PutAsync(string bearer, Guid id, object body) =>
        App.SendAsync(HttpMethod.Put, EntryUrl(id), body, bearer);

    // ---------------------------------------------------------------- targets without a save

    [Fact]
    public async Task AnUnsavedCatalogueRecipe_CanBePlanned_201()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await AddEntryAsync(session.AccessToken, Today(App), "dinner", "recipe", ShoppingSeed.Soup);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var entry = await TestApp.JsonAsync(response);
        entry.GetProperty("target").GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
        entry.GetProperty("target").GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);

        // Planning does not save the recipe.
        var dashboard = await TestApp.JsonAsync(await App.GetAsync(DashboardUrl, session.AccessToken));
        dashboard.GetProperty("savedRecipeCount").GetInt32().ShouldBe(0);
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    public async Task AnotherUsersRecipe_IsNotFound_WhenPlanned(Visibility visibility)
    {
        await StartSeededAsync();
        var (owner, _) = await SignedInAsync(RoleLevel.Pro);
        var (_, me) = await SignedInAsync(RoleLevel.Pro);
        var theirs = await AddOwnRecipeAsync(owner.Id, $"theirs-{visibility}", visibility);

        using var response = await AddEntryAsync(me.AccessToken, Today(App), "dinner", "recipe", theirs);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task MyOwnApprovedPrivateRecipe_CanBePlanned_201()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var own = await AddOwnRecipeAsync(user.Id, "my-private-stew", Visibility.Private);

        using var response = await AddEntryAsync(session.AccessToken, Today(App), "lunch", "recipe", own);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AnUnknownRecipe_IsNotFound()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await AddEntryAsync(session.AccessToken, Today(App), "lunch", "recipe", Guid.NewGuid());

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AnotherUsersSavedMenu_AndCustomMenu_AreNotFound()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, me) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(owner.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        await SaveMenuAsync(owner.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var customMenu = await CreateMenuIdAsync(owner.AccessToken, "Theirs", (ShoppingSeed.Soup, "main"));
        var savedMenu = FridgeFork.Application.Suggestions.Local.MenuKey.From(ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        using var saved = await AddEntryAsync(me.AccessToken, Today(App), "dinner", "savedMenu", savedMenu);
        using var custom = await AddEntryAsync(me.AccessToken, Today(App), "dinner", "customMenu", customMenu);

        await saved.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await custom.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- time of day

    [Fact]
    public async Task ATime_RoundTrips_ThroughPostListGetAndPut()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var today = Today(App);

        var created = await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, time: "19:30:00");
        created.GetProperty("time").GetString().ShouldBe("19:30:00");
        var id = created.GetProperty("id").GetGuid();

        var plan = await PlanAsync(token, today, today);
        plan.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("time").GetString().ShouldBe("19:30:00");

        using var put = await PutAsync(token, id, new { date = Iso(today), slot = "dinner", position = 0, servings = (int?)null, time = "20:15:00" });
        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(put)).GetProperty("time").GetString().ShouldBe("20:15:00");

        var after = await PlanAsync(token, today, today);
        after.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("time").GetString().ShouldBe("20:15:00");
    }

    [Fact]
    public async Task AnEntryWithoutATime_HasANullTime()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        var created = await AddEntryOkAsync(session.AccessToken, Today(App), "dinner", "recipe", ShoppingSeed.Soup);

        created.GetProperty("time").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task APutWithoutATime_ClearsIt()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var today = Today(App);
        var id = (await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, time: "08:05:00")).GetProperty("id").GetGuid();

        using var put = await PutAsync(token, id, new { date = Iso(today), slot = "dinner", position = 0, servings = (int?)null });

        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(put)).GetProperty("time").ValueKind.ShouldBe(JsonValueKind.Null);
        var plan = await PlanAsync(token, today, today);
        plan.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("time").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ATimeWithSeconds_IsA400_OnTime_OnPostAndPut()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var today = Today(App);

        using var post = await AddEntryAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, time: "18:30:15");
        (await post.ShouldBeValidationProblemAsync()).ShouldContain(n => n.Equals("time", StringComparison.OrdinalIgnoreCase));

        var id = (await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup)).GetProperty("id").GetGuid();
        using var put = await PutAsync(token, id, new { date = Iso(today), slot = "dinner", position = 0, servings = (int?)null, time = "18:30:15" });
        (await put.ShouldBeValidationProblemAsync()).ShouldContain(n => n.Equals("time", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithinADayAndSlot_TimedEntriesComeFirst_ByTime_ThenPosition()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var today = Today(App);
        var untimedFirst = await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, position: 0);
        var late = await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, position: 1, time: "21:00:00");
        var untimedSecond = await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, position: 2);
        var early = await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup, position: 3, time: "17:45:00");
        var lunch = await AddEntryOkAsync(token, today, "lunch", "recipe", ShoppingSeed.Soup, position: 5, time: "13:00:00");

        var plan = await PlanAsync(token, today, today);

        plan.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToArray().ShouldBe([
            lunch.GetProperty("id").GetGuid(),
            early.GetProperty("id").GetGuid(),
            late.GetProperty("id").GetGuid(),
            untimedFirst.GetProperty("id").GetGuid(),
            untimedSecond.GetProperty("id").GetGuid(),
        ], "the slot rank first, then timed before untimed, by time, then position");
    }

    // ---------------------------------------------------------------- shopping list and export

    [Fact]
    public async Task ShoppingListFromAPlan_WithUnsavedCatalogueRecipes_AddsTheirIngredients()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var today = Today(App);
        await AddEntryOkAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup);

        using var push = await App.PostAsync(PushUrl, new { from = Iso(today), to = Iso(today) }, token);

        push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Token));
        var pushed = await TestApp.JsonAsync(push);
        pushed.GetProperty("recipeCount").GetInt32().ShouldBe(1);
        pushed.GetProperty("skippedCount").GetInt32().ShouldBe(0);
        pushed.GetProperty("added").GetInt32().ShouldBeGreaterThan(0);
        var list = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me/shopping-list?lang=en", token));
        list.GetProperty("items").GetArrayLength().ShouldBeGreaterThan(0);
        list.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("productId").GetGuid() == ShoppingSeed.Tomato).ShouldBeTrue();
    }

    [Fact]
    public async Task TheDataExport_IncludesThePlannedTime()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await AddEntryOkAsync(token, Today(App), "dinner", "recipe", ShoppingSeed.Soup, time: "19:30:00");

        using var response = await App.GetAsync("/api/v1/me/export?lang=en", token);
        var text = await response.Content.ReadAsStringAsync(Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var json = JsonDocument.Parse(text);
        var entry = json.RootElement.GetProperty("data").GetProperty("mealPlan").EnumerateArray().ShouldHaveSingleItem();
        entry.GetProperty("time").GetString().ShouldBe("19:30:00");
    }
}
