using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// The meal planner over HTTP: the plan gate (Free 403, deletes allowed, guests 401), the horizon (409
/// <c>planner-horizon-exceeded</c> with <c>plannerDaysAhead</c> and <c>lastPlannableDate</c>; past days allowed), the day cap
/// (20 entries, 409 <c>meal-plan-day-full</c>; a move within a full day is fine, a move onto one is not), appended positions,
/// the list order (Date, Slot breakfast→snack, Position), the range limit, and "add the planned range to the shopping list"
/// (menus expanded, a second push reports <c>alreadyOnList</c>, a full list is 409 and writes nothing).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class MealPlanApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private static string EntryUrl(Guid id) => $"{EntriesUrl}/{id}";

    [Fact]
    public async Task AFreeAccount_IsRefusedThePlanner_403_WithNoSnapMyFridgeHint()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        var today = Today(App);

        using var response = await App.GetAsync($"{PlanUrl}?from={Iso(today)}&to={Iso(today)}", session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
        problem.GetProperty("detail").GetString()!.ShouldNotContain("SnapMyFridge");
    }

    [Fact]
    public async Task AFreeAccount_CanStillDeleteAnEntry_204()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await App.SendAsync(HttpMethod.Delete, EntryUrl(Guid.NewGuid()), bearer: session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AGuest_IsRefused_401()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync($"{PlanUrl}?from=2026-01-01&to=2026-01-02");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnEntry_IsPlannedAndReadBack_WithItsTarget()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);

        var entry = await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);

        entry.GetProperty("date").GetString().ShouldBe(Iso(today));
        entry.GetProperty("slot").GetString().ShouldBe("dinner");
        entry.GetProperty("position").GetInt32().ShouldBe(0);
        entry.GetProperty("target").GetProperty("kind").GetString().ShouldBe("recipe");
        entry.GetProperty("target").GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
        entry.GetProperty("target").GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);

        var plan = await PlanAsync(session.AccessToken, today, today);
        plan.GetProperty("entries").GetArrayLength().ShouldBe(1);
        plan.GetProperty("plannerDaysAhead").GetInt32().ShouldBe(14);
    }

    [Fact]
    public async Task ADayBeyondTheHorizon_Is409_PlannerHorizonExceeded()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);

        using var response = await AddEntryAsync(session.AccessToken, today.AddDays(15), "lunch", "recipe", ShoppingSeed.Soup);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("planner-horizon-exceeded");
        problem.GetProperty("plannerDaysAhead").GetInt32().ShouldBe(14);
        problem.GetProperty("lastPlannableDate").GetString().ShouldBe(Iso(today.AddDays(14)));
    }

    [Fact]
    public async Task TheLastPlannableDay_IsAllowed_AndPastDaysAreAllowed()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);

        using var last = await AddEntryAsync(session.AccessToken, today.AddDays(14), "dinner", "recipe", ShoppingSeed.Soup);
        last.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var past = await AddEntryAsync(session.AccessToken, today.AddDays(-30), "dinner", "recipe", ShoppingSeed.Soup);
        past.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task WithoutAPosition_AnEntryAppendsToTheDayAndSlot()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);

        var first = await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);
        var second = await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);

        first.GetProperty("position").GetInt32().ShouldBe(0);
        second.GetProperty("position").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task ADayHoldsTwentyEntries_AndTheTwentyFirstIs409_MealPlanDayFull()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);
        for (var i = 0; i < 20; i++)
        {
            await AddEntryOkAsync(session.AccessToken, today, "snack", "recipe", ShoppingSeed.Soup);
        }

        using var full = await AddEntryAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);

        var problem = await full.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("meal-plan-day-full");
    }

    [Fact]
    public async Task MovingWithinAFullDay_IsAllowed_ButMovingOntoOneIsNot()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);
        var first = await AddEntryOkAsync(session.AccessToken, today, "snack", "recipe", ShoppingSeed.Soup);
        for (var i = 0; i < 19; i++)
        {
            await AddEntryOkAsync(session.AccessToken, today, "snack", "recipe", ShoppingSeed.Soup);
        }

        var firstId = first.GetProperty("id").GetGuid();
        using var sameDay = await App.SendAsync(
            HttpMethod.Put,
            EntryUrl(firstId),
            new { date = Iso(today), slot = "lunch", position = 0, servings = (int?)null },
            session.AccessToken);
        sameDay.StatusCode.ShouldBe(HttpStatusCode.OK, await sameDay.Content.ReadAsStringAsync(Token));

        var elsewhere = await AddEntryOkAsync(session.AccessToken, today.AddDays(1), "snack", "recipe", ShoppingSeed.Soup);
        using var onto = await App.SendAsync(
            HttpMethod.Put,
            EntryUrl(elsewhere.GetProperty("id").GetGuid()),
            new { date = Iso(today), slot = "snack", position = 0, servings = (int?)null },
            session.AccessToken);

        var problem = await onto.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("meal-plan-day-full");
    }

    [Fact]
    public async Task AMoveBeyondTheHorizon_IsRefused_ButAnEntryLeftThereCanBeEditedOnItsOwnDay()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);
        var entry = await AddEntryOkAsync(session.AccessToken, today, "lunch", "recipe", ShoppingSeed.Soup);
        var id = entry.GetProperty("id").GetGuid();

        using var far = await App.SendAsync(
            HttpMethod.Put,
            EntryUrl(id),
            new { date = Iso(today.AddDays(60)), slot = "lunch", position = 0, servings = (int?)null },
            session.AccessToken);
        (await far.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString()
            .ShouldBe("planner-horizon-exceeded");

        using var sameDay = await App.SendAsync(
            HttpMethod.Put,
            EntryUrl(id),
            new { date = Iso(today), slot = "dinner", position = 3, servings = 6 },
            session.AccessToken);
        sameDay.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheListIsOrderedByDate_ThenSlotBreakfastToSnack_ThenPosition()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);
        await AddEntryOkAsync(session.AccessToken, today.AddDays(1), "breakfast", "recipe", ShoppingSeed.Soup);
        await AddEntryOkAsync(session.AccessToken, today, "snack", "recipe", ShoppingSeed.Soup, position: 0);
        await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup, position: 0);
        await AddEntryOkAsync(session.AccessToken, today, "lunch", "recipe", ShoppingSeed.Soup, position: 0);
        await AddEntryOkAsync(session.AccessToken, today, "breakfast", "recipe", ShoppingSeed.Soup, position: 0);

        var plan = await PlanAsync(session.AccessToken, today, today.AddDays(1));

        // The port documents Breakfast, Lunch, Dinner, Snack; the slots are stored as text, so the store must sort them by
        // the slot's rank, not by its letters (which would give Breakfast, Dinner, Lunch, Snack).
        var order = plan.GetProperty("entries").EnumerateArray()
            .Select(e => $"{e.GetProperty("date").GetString()} {e.GetProperty("slot").GetString()}")
            .ToArray();
        order.ShouldBe([
            $"{Iso(today)} breakfast",
            $"{Iso(today)} lunch",
            $"{Iso(today)} dinner",
            $"{Iso(today)} snack",
            $"{Iso(today.AddDays(1))} breakfast",
        ]);
    }

    [Fact]
    public async Task ARangeOfMoreThanOneQuarter_IsA400()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var today = Today(App);

        using var response = await App.GetAsync($"{PlanUrl}?from={Iso(today)}&to={Iso(today.AddDays(100))}", session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task AddToShoppingList_ExpandsMenus_AndASecondPushReportsAlreadyOnList()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta);
        var menuId = await CreateMenuIdAsync(session.AccessToken, "Week", (ShoppingSeed.Pasta, "main"));
        var today = Today(App);
        await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Soup);
        await AddEntryOkAsync(session.AccessToken, today.AddDays(1), "dinner", "customMenu", menuId);

        var range = new { from = Iso(today), to = Iso(today.AddDays(6)) };
        using var first = await App.PostAsync(PushUrl, range, session.AccessToken);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        var pushed = await TestApp.JsonAsync(first);
        pushed.GetProperty("recipeCount").GetInt32().ShouldBe(2, "the menu is expanded into its recipe");
        pushed.GetProperty("skippedCount").GetInt32().ShouldBe(0);
        pushed.GetProperty("added").GetInt32().ShouldBeGreaterThan(0);

        using var second = await App.PostAsync(PushUrl, range, session.AccessToken);
        var again = await TestApp.JsonAsync(second);
        again.GetProperty("added").GetInt32().ShouldBe(0);
        again.GetProperty("alreadyOnList").GetInt32().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task AFullShoppingList_IsA409_AndNothingIsWritten()
    {
        await StartSeededAsync(new Dictionary<string, string?> { ["ShoppingList:MaxItems"] = "1" });
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Pasta);
        var today = Today(App);
        await AddEntryOkAsync(session.AccessToken, today, "dinner", "recipe", ShoppingSeed.Pasta);

        using var push = await App.PostAsync(PushUrl, new { from = Iso(today), to = Iso(today) }, session.AccessToken);

        var problem = await push.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("shopping-list-full");

        var list = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me/shopping-list?lang=en", session.AccessToken));
        list.GetProperty("items").GetArrayLength().ShouldBe(0);
    }
}
