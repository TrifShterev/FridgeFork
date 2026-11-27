using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// <c>pantryStaplesAdded</c> of <c>POST /me/shopping-list/items</c> (missing mode): the pantry staples this call put on the
/// list, for the "check your pantry" reminder. The shopping seed has one staple, salt (Soup and Pasta use it "to taste");
/// the ordering test makes basil one too. Null (never <c>[]</c>) when there is none, in chosen and manual mode, and on a 409.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListPantryStaplesApiTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private string _token = null!;

    private async Task StartAsUserAsync(int? maxItems = null)
    {
        await StartShoppingAsync(maxItems);
        _token = (await SignInAsync()).AccessToken;
    }

    private Task<HttpResponseMessage> MissingAsync(string bearer, string? lang, params Guid[] recipes) =>
        App.PostAsync(lang is null ? $"{ListUrl}/items" : $"{ListUrl}/items?lang={lang}", new { recipeIds = recipes }, bearer);

    private async Task<JsonElement> MissingOkAsync(string bearer, string? lang, params Guid[] recipes)
    {
        using var response = await MissingAsync(bearer, lang, recipes);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task FridgeAsync(string bearer, params (Guid Product, object? Quantity)[] items)
    {
        using var response = await App.PostAsync(
            "/api/v1/me/fridge/items", new { items = items.Select(i => new { productId = i.Product, quantity = i.Quantity }) }, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>The staples of the answer as "productId:name", or null when the field is absent or null (never an empty array).</summary>
    internal static string[]? Staples(JsonElement answer)
    {
        if (!answer.TryGetProperty("pantryStaplesAdded", out var field) || field.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        field.ValueKind.ShouldBe(JsonValueKind.Array);
        field.GetArrayLength().ShouldBeGreaterThan(0, "an empty list is sent as null");
        return [.. field.EnumerateArray().Select(s => $"{s.GetProperty("productId").GetGuid()}:{s.GetProperty("name").GetString()}")];
    }

    [Theory]
    [InlineData("bg", "Сол")]
    [InlineData("en", "Salt")]
    [InlineData("fi", "Suola")]
    public async Task AStapleNotOnTheList_IsListed_WithItsLocalizedName(string lang, string name)
    {
        await StartAsUserAsync();

        var answer = await MissingOkAsync(_token, lang, ShoppingSeed.Soup);

        Staples(answer).ShouldBe([$"{ShoppingSeed.Salt}:{name}"]);
        answer.GetProperty("added").GetInt32().ShouldBe(3, "tomato, salt and the optional basil");
    }

    [Fact]
    public async Task WithoutLang_TheNamesAreBulgarian()
    {
        await StartAsUserAsync();

        Staples(await MissingOkAsync(_token, null, ShoppingSeed.Soup)).ShouldBe([$"{ShoppingSeed.Salt}:Сол"]);
    }

    [Fact]
    public async Task AStapleOnTheListForRecipeA_ThenAddedForRecipeB_IsListed_AsUpdated()
    {
        await StartAsUserAsync();
        Staples(await MissingOkAsync(_token, "en", ShoppingSeed.Soup)).ShouldNotBeNull();

        var second = await MissingOkAsync(_token, "en", ShoppingSeed.Pasta);

        Staples(second).ShouldBe([$"{ShoppingSeed.Salt}:Salt"], "salt gained the Pasta source");
        second.GetProperty("updated").GetInt32().ShouldBeGreaterThan(0);
        SourceTitles(ItemOf(await ListAsync(_token), ShoppingSeed.Salt)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task ReAddingTheSameRecipe_IsNull_NotAnEmptyList()
    {
        await StartAsUserAsync();
        Staples(await MissingOkAsync(_token, "en", ShoppingSeed.Soup)).ShouldNotBeNull();

        var again = await MissingOkAsync(_token, "en", ShoppingSeed.Soup);

        again.GetProperty("added").GetInt32().ShouldBe(0);
        again.GetProperty("alreadyOnList").GetInt32().ShouldBeGreaterThan(0);
        Staples(again).ShouldBeNull();
    }

    [Fact]
    public async Task AStapleTheFridgeCovers_IsNotListed()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Salt, null));

        var answer = await MissingOkAsync(_token, "en", ShoppingSeed.Soup);

        Staples(answer).ShouldBeNull();
        answer.GetProperty("inFridgeCount").GetInt32().ShouldBe(1);
        ProductIdsOf(await ListAsync(_token)).ShouldNotContain(ShoppingSeed.Salt);
    }

    [Fact]
    public async Task ARecipeWithNoStaple_IsNull()
    {
        await StartAsUserAsync();

        var answer = await MissingOkAsync(_token, "en", ShoppingSeed.Cake);

        answer.GetProperty("added").GetInt32().ShouldBe(3);
        Staples(answer).ShouldBeNull();
    }

    [Fact]
    public async Task ChosenMode_EvenForTheStaple_IsNull()
    {
        await StartAsUserAsync();

        using var response = await App.PostAsync(
            $"{ListUrl}/items?lang=en", new { recipeIds = new[] { ShoppingSeed.Soup }, productIds = new[] { ShoppingSeed.Salt } }, _token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var answer = await TestApp.JsonAsync(response);
        answer.GetProperty("added").GetInt32().ShouldBe(1);
        Staples(answer).ShouldBeNull();
    }

    [Fact]
    public async Task ManualMode_EvenForTheStaple_IsNull()
    {
        await StartAsUserAsync();

        using var response = await App.PostAsync(
            $"{ListUrl}/items?lang=en", new { recipeIds = Array.Empty<Guid>(), productIds = new[] { ShoppingSeed.Salt } }, _token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        Staples(await TestApp.JsonAsync(response)).ShouldBeNull();
    }

    [Fact]
    public async Task AFullList_Is409_WithNoPantryField()
    {
        await StartAsUserAsync(maxItems: 1);

        using var response = await MissingAsync(_token, "en", ShoppingSeed.Pasta);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("shopping-list-full");
        problem.TryGetProperty("pantryStaplesAdded", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task SeveralStaples_AreOrderedByName_NotById()
    {
        await StartAsUserAsync();
        // Basil (id ...a6) becomes a staple too: by id Salt (...a5) would come first, by name Basil does.
        await WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Basil).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPantryStaple, true), Token));
        await ReloadIndexAsync();

        Staples(await MissingOkAsync(_token, "en", ShoppingSeed.Soup))
            .ShouldBe([$"{ShoppingSeed.Basil}:Basil", $"{ShoppingSeed.Salt}:Salt"]);
        await DeleteListAsync(_token);
        Staples(await MissingOkAsync(_token, "fi", ShoppingSeed.Soup))
            .ShouldBe([$"{ShoppingSeed.Basil}:Basilika", $"{ShoppingSeed.Salt}:Suola"]);
    }

    [Fact]
    public async Task BulkRemove_DropsOnlyTheCallersItems()
    {
        await StartAsUserAsync();
        var other = (await SignInAsync()).AccessToken;
        await MissingOkAsync(_token, "en", ShoppingSeed.Soup);
        await MissingOkAsync(other, "en", ShoppingSeed.Soup);

        using var removed = await RemoveManyAsync(_token, ShoppingSeed.Salt);

        removed.IsSuccessStatusCode.ShouldBeTrue(await removed.Content.ReadAsStringAsync(Token));
        ProductIdsOf(await ListAsync(_token)).ShouldNotContain(ShoppingSeed.Salt);
        ProductIdsOf(await ListAsync(_token)).ShouldContain(ShoppingSeed.Tomato, "only the named product went");
        ProductIdsOf(await ListAsync(other)).ShouldContain(ShoppingSeed.Salt, "another user's list is untouched");
        ProductIdsOf(await ListAsync(other)).Length.ShouldBe(3);
    }
}
