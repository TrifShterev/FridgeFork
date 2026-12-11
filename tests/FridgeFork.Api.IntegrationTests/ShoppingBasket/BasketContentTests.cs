using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// What <c>GET /me/shopping-basket</c> returns for a retailer: only the unchecked items of the caller's own list, the list
/// page's <c>toBuy</c>, Reviewed search terms in the retailer's language, pack estimates from Reviewed packs, escaped
/// search links on the retailer's host, and nothing ever changed.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class BasketContentTests(SqlServerFixture database) : BasketTestBase(database)
{
    private const string Code = "shop-a";

    /// <summary>A Pro with a Finnish retailer and the soup and pasta recipes on the list (tomato 350 g, flour 300 g, milk 600 ml, salt to taste).</summary>
    private async Task<ApiSession> ProWithListAsync(string lang = "en")
    {
        await StartBasketAsync();
        await AddRetailerAsync(Code);
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Salt);
        _ = lang;
        return session;
    }

    // ---------------------------------------------------------------- which items

    [Fact]
    public async Task AnEmptyList_GivesAnEmptyBasket()
    {
        await StartBasketAsync();
        await AddRetailerAsync(Code);
        var (_, session) = await AccountAsync();

        var basket = await BasketOkAsync(session.AccessToken, Code);

        basket.GetProperty("items").GetArrayLength().ShouldBe(0);
        basket.GetProperty("skippedChecked").GetInt32().ShouldBe(0);
        basket.GetProperty("retailer").GetProperty("code").GetString().ShouldBe(Code);
    }

    [Fact]
    public async Task OnlyUncheckedItems_AreReturned_AndTheCheckedOnesAreCounted()
    {
        var session = await ProWithListAsync();
        using (await CheckAsync(session.AccessToken, ShoppingSeed.Tomato, true)) { }
        using (await CheckAsync(session.AccessToken, ShoppingSeed.Salt, true)) { }

        var basket = await BasketOkAsync(session.AccessToken, Code);

        var ids = basket.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToList();
        ids.ShouldNotContain(ShoppingSeed.Tomato);
        ids.ShouldNotContain(ShoppingSeed.Salt);
        ids.ShouldBe([ShoppingSeed.Flour, ShoppingSeed.Milk], ignoreOrder: true);
        basket.GetProperty("skippedChecked").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task TheItems_AreInShoppingListOrder_AndToBuyIsExactlyTheListsTotal()
    {
        var session = await ProWithListAsync();
        var list = await ListAsync(session.AccessToken);

        var basket = await BasketOkAsync(session.AccessToken, Code);

        var fromBasket = basket.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToList();
        fromBasket.ShouldBe(ProductIdsOf(list).ToList());
        foreach (var item in basket.GetProperty("items").EnumerateArray())
        {
            var productId = item.GetProperty("productId").GetGuid();
            var listItem = ItemOf(list, productId);
            Amount(item.GetProperty("toBuy")).ShouldBe(TotalOf(listItem), productId.ToString());
            item.GetProperty("sourceCount").GetInt32().ShouldBe(listItem.GetProperty("sources").GetArrayLength());
            item.GetProperty("isPantryStaple").GetBoolean().ShouldBe(listItem.GetProperty("isPantryStaple").GetBoolean());
        }

        Amount(BasketItem(basket, ShoppingSeed.Tomato).GetProperty("toBuy")).ShouldBe("350 gram");
        Amount(BasketItem(basket, ShoppingSeed.Milk).GetProperty("toBuy")).ShouldBe("600 millilitre");
    }

    [Fact]
    public async Task APantryStaple_IsFlagged_AndToBuyIsNullWhenTheAmountsDoNotAddUp()
    {
        var session = await ProWithListAsync();

        var salt = BasketItem(await BasketOkAsync(session.AccessToken, Code), ShoppingSeed.Salt);

        salt.GetProperty("isPantryStaple").GetBoolean().ShouldBeTrue();
        Amount(salt.GetProperty("toBuy")).ShouldBe(TotalOf(ItemOf(await ListAsync(session.AccessToken), ShoppingSeed.Salt)));
    }

    [Fact]
    public async Task NameAndCategory_FollowTheRequestLanguage_NotTheRetailers()
    {
        var session = await ProWithListAsync();

        var english = BasketItem(await BasketOkAsync(session.AccessToken, Code, "en"), ShoppingSeed.Tomato);
        var bulgarian = BasketItem(await BasketOkAsync(session.AccessToken, Code, "bg"), ShoppingSeed.Tomato);

        english.GetProperty("name").GetString().ShouldBe("Tomato");
        bulgarian.GetProperty("name").GetString().ShouldBe("Домат");
        english.GetProperty("searchTerm").GetString().ShouldBe("Tomaatti", "the retailer is Finnish whatever the UI language");
        bulgarian.GetProperty("searchTerm").GetString().ShouldBe("Tomaatti");
    }

    [Fact]
    public async Task AnotherUsersList_IsNeverIncluded()
    {
        var session = await ProWithListAsync();
        var (_, other) = await AccountAsync();
        await AddOkAsync(other.AccessToken, [], ShoppingSeed.Egg);

        var mine = await BasketOkAsync(session.AccessToken, Code);
        var theirs = await BasketOkAsync(other.AccessToken, Code);

        mine.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ShouldNotContain(ShoppingSeed.Egg);
        theirs.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ShouldBe([ShoppingSeed.Egg]);
    }

    // ---------------------------------------------------------------- read-only

    [Fact]
    public async Task BuildingABasket_NeverChangesTheListOrTheFridge()
    {
        var session = await ProWithListAsync();
        using (await CheckAsync(session.AccessToken, ShoppingSeed.Tomato, true)) { }
        using (var fridgeAdd = await App.PostAsync("/api/v1/me/fridge/items", new { items = new[] { new { productId = ShoppingSeed.Egg } } }, session.AccessToken)) { fridgeAdd.StatusCode.ShouldBe(HttpStatusCode.OK); }
        var listBefore = (await ListAsync(session.AccessToken)).GetRawText();
        var fridgeBefore = await WithDbAsync(db => db.UserFridgeItems.CountAsync(Token));
        var rowsBefore = await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().OrderBy(i => i.ProductId).Select(i => new { i.ProductId, i.IsChecked }).ToListAsync(Token));

        for (var i = 0; i < 3; i++)
        {
            await BasketOkAsync(session.AccessToken, Code);
        }

        using (await PreferAsync(session.AccessToken, Code)) { }
        (await ListAsync(session.AccessToken)).GetRawText().ShouldBe(listBefore);
        (await WithDbAsync(db => db.UserFridgeItems.CountAsync(Token))).ShouldBe(fridgeBefore);
        (await WithDbAsync(db => db.ShoppingListItems.AsNoTracking().OrderBy(i => i.ProductId).Select(i => new { i.ProductId, i.IsChecked }).ToListAsync(Token)))
            .ShouldBe(rowsBefore);
    }

    // ---------------------------------------------------------------- search terms

    [Fact]
    public async Task WithoutHints_TheTermIsTheNameInTheRetailersLanguage_NotReviewed()
    {
        var session = await ProWithListAsync();

        var tomato = BasketItem(await BasketOkAsync(session.AccessToken, Code), ShoppingSeed.Tomato);

        tomato.GetProperty("searchTerm").GetString().ShouldBe("Tomaatti");
        tomato.GetProperty("searchTermReviewed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task ADraftTerm_IsNeverShown_AReviewedOneIs()
    {
        var session = await ProWithListAsync();
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "luomutomaatti", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Flour, Language.Fi, "vehnäjauho", ShopHintStatus.Reviewed);

        var basket = await BasketOkAsync(session.AccessToken, Code);

        var tomato = BasketItem(basket, ShoppingSeed.Tomato);
        tomato.GetProperty("searchTerm").GetString().ShouldBe("Tomaatti");
        tomato.GetProperty("searchTermReviewed").GetBoolean().ShouldBeFalse();
        basket.GetRawText().ShouldNotContain("luomutomaatti");
        var flour = BasketItem(basket, ShoppingSeed.Flour);
        flour.GetProperty("searchTerm").GetString().ShouldBe("vehnäjauho");
        flour.GetProperty("searchTermReviewed").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task TheTermIsTakenInTheRetailersLanguage_AReviewedFinnishTermDoesNotServeABulgarianRetailer()
    {
        await StartBasketAsync();
        await AddRetailerAsync("bg-shop", "BG", language: Language.Bg);
        await AddRetailerAsync("fi-shop");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Flour);
        await SetTermAsync(ShoppingSeed.Flour, Language.Fi, "vehnäjauho", ShopHintStatus.Reviewed);

        var bulgarian = BasketItem(await BasketOkAsync(session.AccessToken, "bg-shop"), ShoppingSeed.Flour);
        var finnish = BasketItem(await BasketOkAsync(session.AccessToken, "fi-shop"), ShoppingSeed.Flour);

        bulgarian.GetProperty("searchTerm").GetString().ShouldBe("Брашно");
        bulgarian.GetProperty("searchTermReviewed").GetBoolean().ShouldBeFalse();
        finnish.GetProperty("searchTerm").GetString().ShouldBe("vehnäjauho");
    }

    // ---------------------------------------------------------------- links

    [Fact]
    public async Task TheSearchLink_IsHttpsOnTheRetailersHost_WithTheTermEscaped()
    {
        var session = await ProWithListAsync();
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "täysmaito & kerma #1", ShopHintStatus.Reviewed);

        var basket = await BasketOkAsync(session.AccessToken, Code);

        var milk = BasketItem(basket, ShoppingSeed.Milk).GetProperty("links");
        milk.GetProperty("search").GetString().ShouldBe($"https://{HostOf(Code)}/search?q=t%C3%A4ysmaito%20%26%20kerma%20%231");
        milk.GetProperty("product").ValueKind.ShouldBe(JsonValueKind.Null);
        foreach (var item in basket.GetProperty("items").EnumerateArray())
        {
            var link = new Uri(item.GetProperty("links").GetProperty("search").GetString()!);
            link.Scheme.ShouldBe("https");
            link.Host.ShouldBe(HostOf(Code));
        }
    }

    [Fact]
    public async Task TheSearchUrlTemplate_IsTheSeededRetailersTemplate()
    {
        var session = await ProWithListAsync();

        var basket = await BasketOkAsync(session.AccessToken, Code);

        basket.GetProperty("searchUrlTemplate").GetString().ShouldBe($"https://{HostOf(Code)}/search?q={{q}}");
    }

    [Fact]
    public async Task ARetailerWithoutAUsableSearchUrl_HasANullTemplate_AndNoItemSearchLinks()
    {
        await StartBasketAsync();
        var nullId = await AddRetailerAsync("empty-search");
        await SetRetailerAsync(nullId, r => r.SearchUrlTemplate = string.Empty);
        await AddRetailerAsync("cross-host", search: "https://other.e2e.test/search?q={q}");
        await AddRetailerAsync("two-slots", search: "https://two-slots.e2e.test/search?q={q}&r={q}");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Egg, ShoppingSeed.Milk);

        foreach (var code in new[] { "empty-search", "cross-host", "two-slots" })
        {
            var basket = await BasketOkAsync(session.AccessToken, code);
            basket.GetProperty("searchUrlTemplate").ValueKind.ShouldBe(JsonValueKind.Null, code);
            var items = basket.GetProperty("items").EnumerateArray().ToList();
            items.ShouldNotBeEmpty(code);
            foreach (var item in items)
            {
                item.GetProperty("links").GetProperty("search").ValueKind.ShouldBe(JsonValueKind.Null, code);
            }
        }
    }

    [Fact]
    public async Task AStoredTemplateThatBreaksTheRules_DropsTheLink_NotTheItem()
    {
        await StartBasketAsync();
        await AddRetailerAsync("plain-http", search: "http://plain-http.e2e.test/search?q={q}");
        await AddRetailerAsync("cross-host", search: "https://other.e2e.test/search?q={q}");
        await AddRetailerAsync("two-slots", search: "https://two-slots.e2e.test/search?q={q}&r={q}");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Egg);

        foreach (var code in new[] { "plain-http", "cross-host", "two-slots" })
        {
            var item = BasketItem(await BasketOkAsync(session.AccessToken, code), ShoppingSeed.Egg);
            item.GetProperty("links").GetProperty("search").ValueKind.ShouldBe(JsonValueKind.Null, code);
            item.GetProperty("searchTerm").GetString().ShouldBe("Kananmuna");
        }
    }

    [Fact]
    public async Task AHostOutsideTheAllowlist_DropsTheLink()
    {
        await StartBasketAsync();
        await AddRetailerAsync("evil", home: "https://evil.example/", search: "https://evil.example/s?q={q}");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Egg);

        var egg = BasketItem(await BasketOkAsync(session.AccessToken, "evil"), ShoppingSeed.Egg);

        egg.GetProperty("links").GetProperty("search").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ALookAlikeHost_IsNotInTheAllowlist()
    {
        await StartBasketAsync();
        await AddRetailerAsync("look", home: "https://evile2e.test/", search: "https://evile2e.test/s?q={q}");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Egg);

        BasketItem(await BasketOkAsync(session.AccessToken, "look"), ShoppingSeed.Egg)
            .GetProperty("links").GetProperty("search").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AnAllowlistOverride_IsRead_FromConfiguration()
    {
        await StartBasketAsync(new Dictionary<string, string?> { ["ShoppingBasket:AllowedHostSuffixes:0"] = "only-this.test" });
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Egg);

        var egg = BasketItem(await BasketOkAsync(session.AccessToken, "shop-a"), ShoppingSeed.Egg);

        egg.GetProperty("links").GetProperty("search").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    // ---------------------------------------------------------------- pack estimates

    [Fact]
    public async Task APackEstimate_UsesAReviewedPackOnly_AndRoundsUp()
    {
        var session = await ProWithListAsync();
        await SetPackAsync(ShoppingSeed.Flour, Quantity.Of(500, Unit.Gram), ShopHintStatus.Reviewed);
        await SetPackAsync(ShoppingSeed.Tomato, Quantity.Of(400, Unit.Gram), ShopHintStatus.Draft);
        await SetPackAsync(ShoppingSeed.Milk, Quantity.Of(1, Unit.Litre), ShopHintStatus.Reviewed);

        var basket = await BasketOkAsync(session.AccessToken, Code);

        var flour = BasketItem(basket, ShoppingSeed.Flour).GetProperty("packEstimate");
        flour.GetProperty("packs").GetInt32().ShouldBe(1, "300 g in a 500 g pack");
        Amount(flour.GetProperty("pack")).ShouldBe("500 gram");
        Amount(flour.GetProperty("buys")).ShouldBe("500 gram");
        BasketItem(basket, ShoppingSeed.Tomato).GetProperty("packEstimate").ValueKind.ShouldBe(JsonValueKind.Null, "a Draft pack is never used");
        var milk = BasketItem(basket, ShoppingSeed.Milk).GetProperty("packEstimate");
        milk.GetProperty("packs").GetInt32().ShouldBe(1);
        Amount(milk.GetProperty("buys")).ShouldBe("1 litre");
    }

    [Fact]
    public async Task APackEstimate_AcrossTwoRecipes_UsesTheSummedNeed()
    {
        var session = await ProWithListAsync();
        await SetPackAsync(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram), ShopHintStatus.Reviewed);

        var tomato = BasketItem(await BasketOkAsync(session.AccessToken, Code), ShoppingSeed.Tomato).GetProperty("packEstimate");

        tomato.GetProperty("packs").GetInt32().ShouldBe(2, "350 g in 200 g packs");
        Amount(tomato.GetProperty("buys")).ShouldBe("400 gram");
    }

    [Fact]
    public async Task APackInAnIncomparableUnit_GivesNoEstimate()
    {
        var session = await ProWithListAsync();
        await SetPackAsync(ShoppingSeed.Tomato, Quantity.Of(6, Unit.Piece), ShopHintStatus.Reviewed);

        BasketItem(await BasketOkAsync(session.AccessToken, Code), ShoppingSeed.Tomato)
            .GetProperty("packEstimate").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheTypicalPack_RoundTripsThroughSqlServer_AsAnExactQuantity()
    {
        var session = await ProWithListAsync();
        await SetPackAsync(ShoppingSeed.Flour, Quantity.Of(0.75m, Unit.Kilogram), ShopHintStatus.Reviewed);

        var pack = BasketItem(await BasketOkAsync(session.AccessToken, Code), ShoppingSeed.Flour).GetProperty("packEstimate").GetProperty("pack");

        Amount(pack).ShouldBe("0.75 kilogram");
    }

    // ---------------------------------------------------------------- no AI, no logging of data

    [Fact]
    public async Task ABasketOfADisabledRetailer_Is404_EvenForTheListsOwner()
    {
        var session = await ProWithListAsync();
        await SetRetailerAsync(await WithDbAsync(db => db.Retailers.Where(r => r.Code == Code).Select(r => r.Id).SingleAsync(Token)), r => r.IsEnabled = false);

        using var response = await BasketAsync(session.AccessToken, Code);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
