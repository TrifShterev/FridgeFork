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
/// The shop-hint review: <c>GET /admin/shop-hints</c> (the queue) and <c>PUT /admin/products/{id}/shop-hints</c> (approve,
/// edit, remove), including the 404/409/400 answers, the audit row and the effect on what a shopper sees.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class AdminShopHintApiTests(SqlServerFixture database) : BasketTestBase(database)
{
    private const string QueueUrl = "/api/v1/admin/shop-hints";

    private static string HintsUrl(Guid productId) => $"/api/v1/admin/products/{productId}/shop-hints";

    private Task<HttpResponseMessage> ReviewAsync(string token, Guid productId, object body) =>
        App.SendAsync(HttpMethod.Put, HintsUrl(productId), body, token);

    private async Task<JsonElement> QueueAsync(string token, string query = "lang=fi")
    {
        using var response = await App.GetAsync($"{QueueUrl}?{query}", token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static Guid[] ProductsOf(JsonElement queue) =>
        [.. queue.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid())];

    // ---------------------------------------------------------------- the queue

    [Fact]
    public async Task Queue_DefaultsToDraft_ShowsBothHintsAndEveryName_AndCountsLists()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, shopper) = await AccountAsync();
        await AddOkAsync(shopper.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato);
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "tomaatti", ShopHintStatus.Draft);
        await SetPackAsync(ShoppingSeed.Tomato, Quantity.Of(500, Unit.Gram), ShopHintStatus.Reviewed);
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "maito", ShopHintStatus.Reviewed);

        var queue = await QueueAsync(admin.AccessToken);

        ProductsOf(queue).ShouldBe([ShoppingSeed.Tomato]);
        queue.GetProperty("status").GetString().ShouldBe("draft");
        queue.GetProperty("lang").GetString().ShouldBe("fi");
        queue.GetProperty("page").GetInt32().ShouldBe(1);
        queue.GetProperty("pageSize").GetInt32().ShouldBe(25);
        queue.GetProperty("totalCount").GetInt32().ShouldBe(1);
        var row = queue.GetProperty("items")[0];
        row.GetProperty("shopSearchTerm").GetString().ShouldBe("tomaatti");
        row.GetProperty("shopSearchTermStatus").GetString().ShouldBe("draft");
        Amount(row.GetProperty("typicalPack")).ShouldBe("500 gram");
        row.GetProperty("typicalPackStatus").GetString().ShouldBe("reviewed", "the reviewer sees both hints as stored");
        row.GetProperty("listCount").GetInt32().ShouldBe(1);
        row.GetProperty("name").GetString().ShouldBe("Tomaatti");
        row.GetProperty("names").GetProperty("bg").GetString().ShouldBe("Домат");
        row.GetProperty("names").GetProperty("en").GetString().ShouldBe("Tomato");
        row.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Tomaatti");
    }

    [Fact]
    public async Task Queue_ReviewedFilter_AndOtherLanguages_AndEmpty()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "maito", ShopHintStatus.Reviewed);
        await SetTermAsync(ShoppingSeed.Egg, Language.Bg, "яйца", ShopHintStatus.Draft);

        ProductsOf(await QueueAsync(admin.AccessToken, "lang=fi&status=reviewed")).ShouldBe([ShoppingSeed.Milk]);
        ProductsOf(await QueueAsync(admin.AccessToken, "lang=fi")).ShouldBeEmpty();
        ProductsOf(await QueueAsync(admin.AccessToken, "lang=bg")).ShouldBe([ShoppingSeed.Egg]);
        (await QueueAsync(admin.AccessToken, "lang=en&status=reviewed")).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Queue_IsPaged_AndOrderedByHowManyListsHoldTheProduct()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, one) = await AccountAsync();
        var (_, two) = await AccountAsync();
        await AddOkAsync(one.AccessToken, [], ShoppingSeed.Milk, ShoppingSeed.Egg);
        await AddOkAsync(two.AccessToken, [], ShoppingSeed.Milk);
        foreach (var product in new[] { ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Flour })
        {
            await SetTermAsync(product, Language.Fi, "t", ShopHintStatus.Draft);
        }

        var first = await QueueAsync(admin.AccessToken, "lang=fi&pageSize=2");
        var second = await QueueAsync(admin.AccessToken, "lang=fi&pageSize=2&page=2");

        ProductsOf(first).ShouldBe([ShoppingSeed.Milk, ShoppingSeed.Egg]);
        ProductsOf(second).ShouldBe([ShoppingSeed.Flour]);
        first.GetProperty("totalCount").GetInt32().ShouldBe(3);
        second.GetProperty("page").GetInt32().ShouldBe(2);
    }

    [Theory]
    [InlineData("lang=xx")]
    [InlineData("status=maybe")]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task Queue_BadQuery_Is400(string query)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync($"{QueueUrl}?{query}", admin.AccessToken);

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task Queue_TheLanguageDefaultsToTheRequestLanguage()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Egg, Language.Bg, "яйца", ShopHintStatus.Draft);

        using var response = await App.GetAsync($"{QueueUrl}?lang=bg", admin.AccessToken);

        (await TestApp.JsonAsync(response)).GetProperty("lang").GetString().ShouldBe("bg");
    }

    // ---------------------------------------------------------------- the review

    [Fact]
    public async Task Review_ANewTerm_IsADraft_AndNeverReachesAShopperUntilApproved()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, shopper) = await AccountAsync();
        await AddRetailerAsync("shop-a");
        await AddOkAsync(shopper.AccessToken, [], ShoppingSeed.Tomato);

        using var draft = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato, new { lang = "fi", shopSearchTerm = "  luomutomaatti ", approve = false });
        var afterDraft = BasketItem(await BasketOkAsync(shopper.AccessToken, "shop-a"), ShoppingSeed.Tomato);
        using var approve = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato, new { lang = "fi", approve = true });
        var afterApprove = BasketItem(await BasketOkAsync(shopper.AccessToken, "shop-a"), ShoppingSeed.Tomato);

        draft.StatusCode.ShouldBe(HttpStatusCode.OK, await draft.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(draft)).GetProperty("shopSearchTerm").GetString().ShouldBe("luomutomaatti");
        afterDraft.GetProperty("searchTerm").GetString().ShouldBe("Tomaatti");
        afterDraft.GetProperty("searchTermReviewed").GetBoolean().ShouldBeFalse();
        (await TestApp.JsonAsync(approve)).GetProperty("shopSearchTermStatus").GetString().ShouldBe("reviewed");
        afterApprove.GetProperty("searchTerm").GetString().ShouldBe("luomutomaatti");
        afterApprove.GetProperty("searchTermReviewed").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Review_APack_ApprovedTogetherWithTheTerm_FeedsThePackEstimate()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, shopper) = await AccountAsync();
        await AddRetailerAsync("shop-a");
        await AddOkAsync(shopper.AccessToken, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        using var response = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato,
            new { lang = "fi", shopSearchTerm = "tomaatti", typicalPack = new { unit = "gram", amount = 200 }, approve = true });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var tomato = BasketItem(await BasketOkAsync(shopper.AccessToken, "shop-a"), ShoppingSeed.Tomato);
        tomato.GetProperty("packEstimate").GetProperty("packs").GetInt32().ShouldBe(2);
        tomato.GetProperty("searchTermReviewed").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Review_Remove_ClearsTheHint()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "tomaatti", ShopHintStatus.Reviewed);
        await SetPackAsync(ShoppingSeed.Tomato, Quantity.Of(500, Unit.Gram), ShopHintStatus.Reviewed);

        using var response = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato, new { lang = "fi", removeShopSearchTerm = true, removeTypicalPack = true });

        var json = await TestApp.JsonAsync(response);
        json.GetProperty("shopSearchTerm").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("typicalPack").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("typicalPackStatus").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Review_IsAudited_WithoutAnyEmail_AndNamesTheActor()
    {
        await StartBasketAsync();
        var (admin, session) = await AdminAsync();

        using var response = await ReviewAsync(session.AccessToken, ShoppingSeed.Tomato, new { lang = "fi", shopSearchTerm = "tomaatti", approve = true });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var audit = (await App.AuditAsync("products.shop-hints-reviewed")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(admin.Id);
        audit.TargetType.ShouldBe("Product");
        audit.TargetId.ShouldBe(ShoppingSeed.Tomato.ToString());
        audit.DetailsJson.ShouldNotBeNull().ShouldNotContain(admin.Email);
        audit.DetailsJson.ShouldContain("tomaatti");
    }

    [Fact]
    public async Task Review_UnknownProduct_Is404_AMissingTranslationIs409_AndNeitherIsAudited()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(db => db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi).ExecuteDeleteAsync(Token));

        using var unknown = await ReviewAsync(admin.AccessToken, Guid.NewGuid(), new { lang = "fi", shopSearchTerm = "x" });
        using var missing = await ReviewAsync(admin.AccessToken, ShoppingSeed.Salt, new { lang = "fi", shopSearchTerm = "suola" });
        using var packOnly = await ReviewAsync(admin.AccessToken, ShoppingSeed.Salt, new { lang = "fi", typicalPack = new { unit = "kilogram", amount = 1 }, approve = true });

        await unknown.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await missing.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("product-translation-missing");
        packOnly.StatusCode.ShouldBe(HttpStatusCode.OK, "a pack needs no translation");
        (await App.AuditAsync("products.shop-hints-reviewed")).Count.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(InvalidReviews))]
    public async Task Review_InvalidBodies_Are400_AndChangeNothing(string name, object body)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato, body);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty(name);
        (await WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Tomato).Select(p => p.TypicalPack).SingleAsync(Token))).ShouldBeNull();
        (await App.AuditAsync("products.shop-hints-reviewed")).ShouldBeEmpty();
    }

    public static TheoryData<string, object> InvalidReviews => new()
    {
        { "nothing to do", new { lang = "fi" } },
        { "blank term", new { lang = "fi", shopSearchTerm = "   " } },
        { "multi-line term", new { lang = "fi", shopSearchTerm = "a\nb" } },
        { "term over 80", new { lang = "fi", shopSearchTerm = new string('t', 81) } },
        { "term and remove", new { lang = "fi", shopSearchTerm = "x", removeShopSearchTerm = true } },
        { "pack and remove", new { lang = "fi", typicalPack = new { unit = "gram", amount = 1 }, removeTypicalPack = true } },
        { "zero pack", new { lang = "fi", typicalPack = new { unit = "gram", amount = 0 } } },
        { "range pack", new { lang = "fi", typicalPack = new { unit = "gram", amount = 1, amountMax = 2 } } },
        { "to taste pack", new { lang = "fi", typicalPack = new { unit = "toTaste", amount = 1 } } },
        { "no amount", new { lang = "fi", typicalPack = new { unit = "gram" } } },
        { "huge pack", new { lang = "fi", typicalPack = new { unit = "gram", amount = 100001 } } },
    };

    [Fact]
    public async Task Review_AMissingLang_Is400_AndAnEmptyProductIdIs400()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var noLang = await ReviewAsync(admin.AccessToken, ShoppingSeed.Tomato, new { shopSearchTerm = "x" });
        using var emptyId = await ReviewAsync(admin.AccessToken, Guid.Empty, new { lang = "fi", approve = true });

        noLang.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await emptyId.ShouldBeValidationProblemAsync();
    }
}
