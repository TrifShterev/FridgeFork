using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Recipes;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>Per-recipe servings through the API: add with and without servings, scaled reads, and the PUT route.</summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListServingsApiTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private string _token = null!;

    private async Task StartAsUserAsync()
    {
        await StartShoppingAsync();
        _token = (await SignInAsync()).AccessToken;
    }

    private Task<HttpResponseMessage> AddWithServingsAsync(string token, Guid[] recipes, int? servings, params Guid[] products) =>
        App.PostAsync($"{ListUrl}/items", new { recipeIds = recipes, productIds = products, servings }, token);

    private Task<HttpResponseMessage> PutServingsAsync(string? token, Guid recipeId, int servings) =>
        App.SendAsync(HttpMethod.Put, $"{ListUrl}/recipes/{recipeId}/servings", new { servings }, token);

    private static string Scaled(decimal grams, int baseServings, int servings) =>
        Amount(JsonSerializer.SerializeToElement(
            new { unit = "gram", amount = ServingsScaler.Scale(Quantity.Of(grams, Unit.Gram), baseServings, servings).Amount }));

    private static JsonElement SourceOf(JsonElement item, Guid recipeId) =>
        item.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("recipeId").GetGuid() == recipeId);

    // ---------------------------------------------------------------- add and read

    [Fact]
    public async Task Add_WithServings_ThenGet_ShowsScaledAmounts_AndEchoesServings()
    {
        await StartAsUserAsync();

        using var response = await AddWithServingsAsync(_token, [ShoppingSeed.Soup], 6, ShoppingSeed.Tomato);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));

        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        var source = SourceOf(tomato, ShoppingSeed.Soup);
        source.GetProperty("servings").GetInt32().ShouldBe(6);
        source.GetProperty("baseServings").GetInt32().ShouldBe(4);
        TotalOf(tomato).ShouldBe(Scaled(200, 4, 6));
        TotalOf(tomato).ShouldNotBe("200 gram");
    }

    [Fact]
    public async Task Add_WithoutServings_StartsAtBase_ReAddWithoutKeeps_ReAddWithOverwrites()
    {
        await StartAsUserAsync();

        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        SourceOf(ItemOf(await ListAsync(_token), ShoppingSeed.Tomato), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(4);

        (await AddWithServingsAsync(_token, [ShoppingSeed.Soup], 6, ShoppingSeed.Tomato)).Dispose();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Salt);
        var kept = await ListAsync(_token);
        SourceOf(ItemOf(kept, ShoppingSeed.Tomato), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(6);
        SourceOf(ItemOf(kept, ShoppingSeed.Salt), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(6);

        (await AddWithServingsAsync(_token, [ShoppingSeed.Soup], 2, ShoppingSeed.Tomato)).Dispose();
        var overwritten = await ListAsync(_token);
        SourceOf(ItemOf(overwritten, ShoppingSeed.Tomato), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(2);
        TotalOf(ItemOf(overwritten, ShoppingSeed.Tomato)).ShouldBe(Scaled(200, 4, 2));
    }

    [Fact]
    public async Task Add_ToTaste_StaysUnscaled()
    {
        await StartAsUserAsync();

        (await AddWithServingsAsync(_token, [ShoppingSeed.Soup], 12, ShoppingSeed.Salt)).Dispose();

        var salt = ItemOf(await ListAsync(_token), ShoppingSeed.Salt);
        salt.GetProperty("total").ValueKind.ShouldBe(JsonValueKind.Null);
        SourceOf(salt, ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(12);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    [InlineData(-1)]
    public async Task Add_ServingsOutOfRange_Is400_OnServings(int servings)
    {
        await StartAsUserAsync();

        using var response = await AddWithServingsAsync(_token, [ShoppingSeed.Soup], servings, ShoppingSeed.Tomato);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Token)).ShouldContain("ervings");
    }

    [Fact]
    public async Task Add_ServingsWithTwoRecipes_OrManual_Is400()
    {
        await StartAsUserAsync();

        using var two = await AddWithServingsAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], 4, ShoppingSeed.Tomato);
        using var manual = await AddWithServingsAsync(_token, [], 4, ShoppingSeed.Sugar);

        two.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        manual.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task TwoRecipesWithDifferentServings_SumTheScaledAmounts()
    {
        await StartAsUserAsync();
        (await AddWithServingsAsync(_token, [ShoppingSeed.Soup], 8, ShoppingSeed.Tomato)).Dispose();
        (await AddWithServingsAsync(_token, [ShoppingSeed.Pasta], 2, ShoppingSeed.Tomato)).Dispose();

        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);

        var expected = ServingsScaler.Scale(Quantity.Of(200, Unit.Gram), 4, 8).Amount!.Value
            + ServingsScaler.Scale(Quantity.Of(150, Unit.Gram), 4, 2).Amount!.Value;
        tomato.GetProperty("total").GetProperty("amount").GetDecimal().ShouldBe(expected);
    }

    // ---------------------------------------------------------------- PUT

    [Fact]
    public async Task Put_OnARecipeOnTheList_Is204_AndRescalesWithoutTouchingTheCheckedState()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();
        var before = await ListAsync(_token);

        using var response = await PutServingsAsync(_token, ShoppingSeed.Soup, 8);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var after = await ListAsync(_token);
        ItemOf(after, ShoppingSeed.Tomato).GetProperty("isChecked").GetBoolean().ShouldBeTrue();
        ItemOf(after, ShoppingSeed.Salt).GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        after.GetProperty("checkedCount").GetInt32().ShouldBe(1);
        ProductIdsOf(after).ShouldBe(ProductIdsOf(before));
        TotalOf(ItemOf(after, ShoppingSeed.Tomato)).ShouldBe(Scaled(200, 4, 8));
        SourceOf(ItemOf(after, ShoppingSeed.Salt), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(8);
    }

    [Fact]
    public async Task Put_OnARecipeNotOnTheList_Is404Problem()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        using var notOnList = await PutServingsAsync(_token, ShoppingSeed.Pasta, 6);
        using var unknown = await PutServingsAsync(_token, Guid.NewGuid(), 6);

        await notOnList.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Put_OutOfRange_Is400(int servings)
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        using var response = await PutServingsAsync(_token, ShoppingSeed.Soup, servings);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        SourceOf(ItemOf(await ListAsync(_token), ShoppingSeed.Tomato), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(4);
    }

    [Fact]
    public async Task Put_AsAGuest_Is401()
    {
        await StartAsUserAsync();

        using var response = await PutServingsAsync(null, ShoppingSeed.Soup, 6);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Put_OnAnotherUsersRecipe_Is404_AndTheirServingsAreUnchanged()
    {
        await StartAsUserAsync();
        var a = _token;
        var b = (await SignInAsync()).AccessToken;
        (await AddWithServingsAsync(a, [ShoppingSeed.Soup], 6, ShoppingSeed.Tomato)).Dispose();

        using var response = await PutServingsAsync(b, ShoppingSeed.Soup, 1);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        SourceOf(ItemOf(await ListAsync(a), ShoppingSeed.Tomato), ShoppingSeed.Soup).GetProperty("servings").GetInt32().ShouldBe(6);
        (await ListAsync(b)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Put_AfterTheLastItemOfTheRecipeIsRemoved_Is404()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        using var okBefore = await PutServingsAsync(_token, ShoppingSeed.Soup, 6);
        okBefore.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await RemoveAsync(_token, ShoppingSeed.Tomato)).Dispose();

        using var response = await PutServingsAsync(_token, ShoppingSeed.Soup, 6);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListRecipes.Count()))).ShouldBe(0);
    }
}
