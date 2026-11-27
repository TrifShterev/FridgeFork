using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// <c>pantryStaplesAdded</c> of <c>POST /me/meal-plan/shopping-list</c> (the planner fill): the same rules as the missing add
/// of the shopping list. Salt is the seed's staple (Soup, Pasta); null (never <c>[]</c>) when none, when the fridge covers it,
/// when the range adds nothing new, and on a 409.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class MealPlanPantryStaplesApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private string _token = null!;
    private DateOnly _today;

    private async Task StartPlannedAsync(Guid[] recipes, IReadOnlyDictionary<string, string?>? settings = null)
    {
        await StartSeededAsync(settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        _token = session.AccessToken;
        _today = Today(App);
        await SaveRecipesAsync(_token, recipes);
        foreach (var recipe in recipes)
        {
            await AddEntryOkAsync(_token, _today, "dinner", "recipe", recipe);
        }
    }

    private Task<HttpResponseMessage> PushAsync(string? lang) =>
        App.PostAsync(lang is null ? PushUrl : $"{PushUrl}?lang={lang}", new { from = Iso(_today), to = Iso(_today.AddDays(6)) }, _token);

    private async Task<JsonElement> PushOkAsync(string? lang)
    {
        using var response = await PushAsync(lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    [Theory]
    [InlineData("bg", "Сол")]
    [InlineData("en", "Salt")]
    [InlineData("fi", "Suola")]
    public async Task APlannedRecipeWithAStaple_ListsIt_InTheRequestLanguage(string lang, string name)
    {
        await StartPlannedAsync([ShoppingSeed.Soup]);

        ShoppingListPantryStaplesApiTests.Staples(await PushOkAsync(lang)).ShouldBe([$"{ShoppingSeed.Salt}:{name}"]);
    }

    [Fact]
    public async Task ASecondPush_IsNull()
    {
        await StartPlannedAsync([ShoppingSeed.Soup]);
        (await PushOkAsync("en")).GetProperty("added").GetInt32().ShouldBeGreaterThan(0);

        var again = await PushOkAsync("en");

        again.GetProperty("added").GetInt32().ShouldBe(0);
        ShoppingListPantryStaplesApiTests.Staples(again).ShouldBeNull();
    }

    [Fact]
    public async Task AStapleOnTheListForAnotherRecipe_IsListedAgain_WhenAnotherRecipeIsPlanned()
    {
        await StartPlannedAsync([ShoppingSeed.Soup]);
        ShoppingListPantryStaplesApiTests.Staples(await PushOkAsync("en")).ShouldNotBeNull();
        await SaveRecipesAsync(_token, ShoppingSeed.Pasta);
        await AddEntryOkAsync(_token, _today, "lunch", "recipe", ShoppingSeed.Pasta);

        ShoppingListPantryStaplesApiTests.Staples(await PushOkAsync("en")).ShouldBe([$"{ShoppingSeed.Salt}:Salt"]);
    }

    [Fact]
    public async Task AStapleTheFridgeCovers_IsNotListed()
    {
        await StartPlannedAsync([ShoppingSeed.Soup]);
        using var fridge = await App.PostAsync("/api/v1/me/fridge/items", new { items = new[] { new { productId = ShoppingSeed.Salt, quantity = (object?)null } } }, _token);
        fridge.StatusCode.ShouldBe(HttpStatusCode.OK, await fridge.Content.ReadAsStringAsync(Token));

        var answer = await PushOkAsync("en");

        ShoppingListPantryStaplesApiTests.Staples(answer).ShouldBeNull();
        answer.GetProperty("inFridgeCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task ARangeWithNoStaple_IsNull()
    {
        await StartPlannedAsync([ShoppingSeed.Cake]);

        var answer = await PushOkAsync("en");

        answer.GetProperty("added").GetInt32().ShouldBeGreaterThan(0);
        ShoppingListPantryStaplesApiTests.Staples(answer).ShouldBeNull();
    }

    [Fact]
    public async Task SeveralStaples_AreOrderedByName()
    {
        await StartPlannedAsync([ShoppingSeed.Soup]);
        await WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Basil).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPantryStaple, true), Token));
        await ReloadCatalogueAsync();

        ShoppingListPantryStaplesApiTests.Staples(await PushOkAsync("en"))
            .ShouldBe([$"{ShoppingSeed.Basil}:Basil", $"{ShoppingSeed.Salt}:Salt"]);
    }

    [Fact]
    public async Task AFullList_Is409_WithNoPantryField()
    {
        await StartPlannedAsync([ShoppingSeed.Pasta], new Dictionary<string, string?> { ["ShoppingList:MaxItems"] = "1" });

        using var push = await PushAsync("en");

        var problem = await push.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("shopping-list-full");
        problem.TryGetProperty("pantryStaplesAdded", out _).ShouldBeFalse();
    }
}
