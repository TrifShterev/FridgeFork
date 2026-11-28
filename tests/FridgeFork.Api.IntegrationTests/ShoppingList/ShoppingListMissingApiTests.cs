using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// "Add missing" and the quantity-aware fridge rule over HTTP: <c>POST /me/shopping-list/items</c> in missing, chosen and
/// manual mode, the counts, the fridge snapshot on the list, servings, the chunked wide add, the list cap (409, nothing
/// written), the fridge being the caller's own, and <c>GET /me/shopping-list/preview</c>. The catalogue is the shopping
/// seed: Cake needs flour 200 g + 50 g, 3 eggs and milk 0.4 l; Pasta needs tomato 150 g, flour 300 g, milk 600 ml and
/// salt; Soup needs tomato 200 g, salt and basil (optional). Eggs stand in for bananas here (the seed has no banana).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListMissingApiTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private const string FridgeItems = "/api/v1/me/fridge/items";
    private const string Preview = "/api/v1/me/shopping-list/preview";

    private string _token = null!;

    private async Task StartAsUserAsync()
    {
        await StartShoppingAsync();
        _token = (await SignInAsync()).AccessToken;
    }

    /// <summary>Puts the products in the caller's fridge (asserts 200): each is (product, quantity or null).</summary>
    private async Task FridgeAsync(string bearer, params (Guid Product, object? Quantity)[] items)
    {
        using var response = await App.PostAsync(FridgeItems, new { items = items.Select(i => new { productId = i.Product, quantity = i.Quantity }) }, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Missing mode: <c>{ recipeIds }</c> with no <c>productIds</c> (the body the clients send).</summary>
    private Task<HttpResponseMessage> MissingAsync(string bearer, Guid[] recipes, int? servings = null) =>
        App.PostAsync($"{ListUrl}/items", new { recipeIds = recipes, servings }, bearer);

    private async Task<JsonElement> MissingOkAsync(string bearer, Guid[] recipes, int? servings = null)
    {
        using var response = await MissingAsync(bearer, recipes, servings);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static object Gram(decimal amount) => new { unit = "gram", amount };

    private static object Piece(decimal amount) => new { unit = "piece", amount };

    private static object Litre(decimal amount) => new { unit = "litre", amount };

    private static JsonElement QuantityOf(JsonElement source, string name) => source.GetProperty(name);

    private static JsonElement FirstQuantity(JsonElement source) => source.GetProperty("quantities")[0];

    private static JsonElement SourceOf(JsonElement item, Guid recipeId) =>
        item.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("recipeId").GetGuid() == recipeId);

    // ---------------------------------------------------------------- the partly-covered add (1 egg in the fridge, 3 needed)

    [Fact]
    public async Task OneEggInTheFridge_ThreeNeeded_GoesOnPartly_AndTheListReadsTwo()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, Piece(1)));

        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake]);

        added.GetProperty("added").GetInt32().ShouldBe(3, "flour, egg and milk are on the list");
        added.GetProperty("updated").GetInt32().ShouldBe(0);
        added.GetProperty("alreadyOnList").GetInt32().ShouldBe(0);
        added.GetProperty("totalCount").GetInt32().ShouldBe(3);
        added.GetProperty("inFridgeCount").GetInt32().ShouldBe(0);
        added.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(1);

        var list = await ListAsync(_token);
        var egg = ItemOf(list, ShoppingSeed.Egg);
        TotalOf(egg).ShouldBe("2 piece");
        Amount(egg.GetProperty("inFridge")).ShouldBe("1 piece");
        SourceTitles(egg).ShouldBe(["Sponge cake"]);
        Amount(FirstQuantity(SourceOf(egg, ShoppingSeed.Cake))).ShouldBe("3 piece");
    }

    [Fact]
    public async Task AFullyCoveredProduct_IsLeftOut_AndTheFridgeAmountIsNotAddedToTheList()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Flour, Gram(1000)));

        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake]);

        added.GetProperty("inFridgeCount").GetInt32().ShouldBe(1, "250 g of flour are needed, 1 kg is in the fridge");
        added.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(0);
        ProductIdsOf(await ListAsync(_token)).ShouldNotContain(ShoppingSeed.Flour);
    }

    [Fact]
    public async Task EverythingInTheFridge_AddsNothing_ReportsZeroCountsAndWritesNothing()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, Piece(5)), (ShoppingSeed.Flour, Gram(1000)), (ShoppingSeed.Milk, Litre(1)));

        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake]);

        added.GetProperty("added").GetInt32().ShouldBe(0);
        added.GetProperty("updated").GetInt32().ShouldBe(0);
        added.GetProperty("alreadyOnList").GetInt32().ShouldBe(0);
        added.GetProperty("totalCount").GetInt32().ShouldBe(0);
        added.GetProperty("inFridgeCount").GetInt32().ShouldBe(3);
        added.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(0);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task TheFridgeIsTheCallersOwn_AnotherUsersEggsDoNotCoverAnything()
    {
        await StartAsUserAsync();
        var other = (await SignInAsync()).AccessToken;
        await FridgeAsync(other, (ShoppingSeed.Egg, Piece(5)));

        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake]);

        added.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(0);
        added.GetProperty("inFridgeCount").GetInt32().ShouldBe(0);
        Amount(ItemOf(await ListAsync(_token), ShoppingSeed.Egg).GetProperty("total")).ShouldBe("3 piece");
    }

    [Fact]
    public async Task AFridgeItemWithoutAmount_CoversTheProduct()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, null));

        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake]);

        added.GetProperty("inFridgeCount").GetInt32().ShouldBe(1);
        ProductIdsOf(await ListAsync(_token)).ShouldNotContain(ShoppingSeed.Egg);
    }

    // ---------------------------------------------------------------- servings

    [Fact]
    public async Task ServingsRescale_ThenLoweringToTheSnapshot_ReadsZero_NotNegative()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, Piece(3)));

        // Cake at 8 servings needs 6 eggs; 3 are in the fridge → 3 to buy, snapshot 3.
        var added = await MissingOkAsync(_token, [ShoppingSeed.Cake], servings: 8);
        added.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(1);
        var egg = ItemOf(await ListAsync(_token), ShoppingSeed.Egg);
        TotalOf(egg).ShouldBe("3 piece");
        Amount(egg.GetProperty("inFridge")).ShouldBe("3 piece");

        // Back to the base 4 servings: 3 eggs needed, the snapshot covers them.
        using var put = await App.SendAsync(HttpMethod.Put, $"{ListUrl}/recipes/{ShoppingSeed.Cake}/servings", new { servings = 4 }, _token);
        put.StatusCode.ShouldBe(HttpStatusCode.NoContent, await put.Content.ReadAsStringAsync(Token));

        TotalOf(ItemOf(await ListAsync(_token), ShoppingSeed.Egg)).ShouldBe("0 piece");
    }

    // ---------------------------------------------------------------- chosen and manual modes ignore the fridge

    [Fact]
    public async Task ChosenMode_IgnoresTheFridge_AndAddsTheProductInFull()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, Piece(5)));

        using var response = await App.PostAsync($"{ListUrl}/items", new { recipeIds = new[] { ShoppingSeed.Cake }, productIds = new[] { ShoppingSeed.Egg } }, _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));

        var body = await TestApp.JsonAsync(response);
        body.GetProperty("added").GetInt32().ShouldBe(1);
        body.GetProperty("inFridgeCount").GetInt32().ShouldBe(0);
        body.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(0);
        var egg = ItemOf(await ListAsync(_token), ShoppingSeed.Egg);
        TotalOf(egg).ShouldBe("3 piece");
        egg.GetProperty("inFridge").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ManualMode_IsAddedByHand_WithNoRecipeLines_AndNoFridgeSnapshot()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Egg, Piece(5)));

        using var response = await App.PostAsync($"{ListUrl}/items", new { recipeIds = Array.Empty<Guid>(), productIds = new[] { ShoppingSeed.Egg } }, _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));

        var egg = ItemOf(await ListAsync(_token), ShoppingSeed.Egg);
        egg.GetProperty("isManual").GetBoolean().ShouldBeTrue();
        egg.GetProperty("inFridge").ValueKind.ShouldBe(JsonValueKind.Null);
        egg.GetProperty("sources").GetArrayLength().ShouldBe(0);
    }

    // ---------------------------------------------------------------- the wide add: more than 12 recipes, more than 100 products

    [Fact]
    public async Task AWideAdd_ThirteenRecipesAndOneHundredElevenProducts_IsAllAdded_NothingDropped()
    {
        await StartAsync(WideSeed.SeedAsync);
        _token = (await SignInAsync()).AccessToken;

        var recipes = new[] { WideSeed.Wide }.Concat(Enumerable.Range(1, WideSeed.Fillers).Select(WideSeed.Filler)).ToArray();

        var added = await MissingOkAsync(_token, recipes);

        added.GetProperty("added").GetInt32().ShouldBe(WideSeed.Products + 1, "110 wide products and the egg");
        added.GetProperty("totalCount").GetInt32().ShouldBe(WideSeed.Products + 1);

        var list = await ListAsync(_token);
        list.GetProperty("totalCount").GetInt32().ShouldBe(WideSeed.Products + 1);
        var egg = ItemOf(list, ShoppingSeed.Egg);
        SourceRecipeIds(egg).Length.ShouldBe(recipes.Length, "every one of the 13 recipes needs the egg");
        TotalOf(egg).ShouldBe($"{recipes.Length} piece");
    }

    // ---------------------------------------------------------------- the list cap

    [Fact]
    public async Task TheListCap_Is409_AndNothingIsWritten_EvenForTheProductsThatWouldFit()
    {
        await StartShoppingAsync(maxItems: 2);
        _token = (await SignInAsync()).AccessToken;

        // Soup's missing products are tomato, salt and basil: three, over the cap of two.
        using var response = await MissingAsync(_token, [ShoppingSeed.Soup]);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("shopping-list-full");
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- access and validation

    [Fact]
    public async Task AGuest_IsRefused_OnMissingMode_AndOnThePreview()
    {
        await StartAsUserAsync();

        using var add = await MissingAsync(bearer: null!, [ShoppingSeed.Cake]);
        using var preview = await App.GetAsync($"{Preview}?recipeId={ShoppingSeed.Cake}", bearer: null);

        add.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        preview.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task EmptyRecipesWithoutProducts_Is400_OnRecipeIds()
    {
        await StartAsUserAsync();

        using var response = await App.PostAsync($"{ListUrl}/items", new { recipeIds = Array.Empty<Guid>() }, _token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Token)).ShouldContain("recipeIds");
    }

    [Fact]
    public async Task ServingsWithTwoRecipes_Is400_InMissingMode()
    {
        await StartAsUserAsync();

        using var response = await MissingAsync(_token, [ShoppingSeed.Cake, ShoppingSeed.Pasta], servings: 4);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnUnknownRecipe_Is404_AndNothingIsWritten()
    {
        await StartAsUserAsync();

        using var response = await MissingAsync(_token, [ShoppingSeed.Cake, Guid.NewGuid()]);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- the recipe-page preview

    [Fact]
    public async Task Preview_CoversEachProduct_InRecipeOrder_WithTheCounts_AndWritesNothing()
    {
        await StartAsUserAsync();
        await FridgeAsync(_token, (ShoppingSeed.Milk, Litre(1)), (ShoppingSeed.Flour, Gram(100)));

        using var response = await App.GetAsync($"{Preview}?recipeId={ShoppingSeed.Pasta}&lang=en", _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var preview = await TestApp.JsonAsync(response);

        preview.GetProperty("baseServings").GetInt32().ShouldBe(4);
        var items = preview.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("productId").GetGuid()).ShouldBe(
            [ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Salt]);

        var tomato = items[0];
        tomato.GetProperty("coverage").GetString().ShouldBe("missing");
        Amount(tomato.GetProperty("toBuy")[0]).ShouldBe("150 gram");

        var flour = items[1];
        flour.GetProperty("coverage").GetString().ShouldBe("partial");
        Amount(flour.GetProperty("need")[0]).ShouldBe("300 gram");
        Amount(flour.GetProperty("inFridge")).ShouldBe("100 gram");
        Amount(flour.GetProperty("toBuy")[0]).ShouldBe("200 gram");

        items[2].GetProperty("coverage").GetString().ShouldBe("covered");
        items[3].GetProperty("coverage").GetString().ShouldBe("missing");

        preview.GetProperty("toBuyCount").GetInt32().ShouldBe(3);
        preview.GetProperty("partlyInFridgeCount").GetInt32().ShouldBe(1);
        preview.GetProperty("inFridgeCount").GetInt32().ShouldBe(1);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Preview_OfAnUnknownRecipe_Is404()
    {
        await StartAsUserAsync();

        using var response = await App.GetAsync($"{Preview}?recipeId={Guid.NewGuid()}", _token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Preview_ServingsOutsideOneToFifty_Is400(int servings)
    {
        await StartAsUserAsync();

        using var response = await App.GetAsync($"{Preview}?recipeId={ShoppingSeed.Cake}&servings={servings}", _token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
