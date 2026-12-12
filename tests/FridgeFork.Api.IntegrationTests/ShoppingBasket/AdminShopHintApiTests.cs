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

    // ---------------------------------------------------------------- the search (q)

    [Theory]
    [InlineData("Брашн", "a0000002")] // BG name fragment
    [InlineData("flou", "a0000002")] // EN name, lower case
    [InlineData("JAUH", "a0000002")] // FI name, upper case
    [InlineData("sugar dra", "a0000007")] // EN name with Machine/Draft status
    [InlineData("  EXT-fl  ", "a0000002")] // ExternalId fragment, trimmed, case-insensitive
    public async Task Search_FindsAHintlessProduct_ByAnyNameOrExternalId_CaseInsensitive(string q, string idPrefix)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(async db =>
        {
            (await db.Products.SingleAsync(p => p.Id == ShoppingSeed.Flour, Token)).ExternalId = "ext-flour-01";
            await db.SaveChangesAsync(Token);
        });

        var queue = await QueueAsync(admin.AccessToken, "lang=fi&q=" + Uri.EscapeDataString(q));

        ProductsOf(queue).ShouldBe([Guid.Parse($"{idPrefix}-0000-0000-0000-000000000000")]);
        var row = queue.GetProperty("items")[0];
        row.GetProperty("shopSearchTerm").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("typicalPack").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Search_NamesCarryTheStoredNameWhateverItsStatus_WhileTheDisplayNameFollowsTheRules()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        var queue = await QueueAsync(admin.AccessToken, "lang=en&q=" + Uri.EscapeDataString("Захар"));

        var row = queue.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        row.GetProperty("names").GetProperty("en").GetString().ShouldBe("Sugar draft", "the unreviewed Machine/Draft name is shown to the reviewer");
        row.GetProperty("names").GetProperty("bg").GetString().ShouldBe("Захар");
        row.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Sokeri");
        row.GetProperty("name").GetString().ShouldBe("Захар", "users see the Bulgarian name while the English one is a draft");
    }

    [Fact]
    public async Task Search_IgnoresTheStatusFilter_IsPaged_AndOrderedByListCountThenProduct()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, shopper) = await AccountAsync();
        await AddOkAsync(shopper.AccessToken, [], ShoppingSeed.Egg);
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "maito", ShopHintStatus.Reviewed);

        // "a" matches several names; Egg is on a list so it comes first.
        var draft = await QueueAsync(admin.AccessToken, "lang=fi&status=draft&q=a&pageSize=3");
        var reviewed = await QueueAsync(admin.AccessToken, "lang=fi&status=reviewed&q=a&pageSize=3");
        var second = await QueueAsync(admin.AccessToken, "lang=fi&q=a&pageSize=3&page=2");

        ProductsOf(draft).ShouldBe(ProductsOf(reviewed));
        draft.GetProperty("status").GetString().ShouldBe("draft");
        reviewed.GetProperty("status").GetString().ShouldBe("reviewed", "the response still echoes the status");
        ProductsOf(draft)[0].ShouldBe(ShoppingSeed.Egg);
        ProductsOf(draft).Length.ShouldBe(3);
        draft.GetProperty("totalCount").GetInt32().ShouldBeGreaterThan(3);
        second.GetProperty("page").GetInt32().ShouldBe(2);
        ProductsOf(second).Intersect(ProductsOf(draft)).ShouldBeEmpty();
        second.GetProperty("totalCount").GetInt32().ShouldBe(draft.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Search_WithNoMatch_IsAnEmptyPage_AndABlankQBehavesAsNoSearch()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "maito", ShopHintStatus.Draft);

        var none = await QueueAsync(admin.AccessToken, "lang=fi&q=zzzzqqq");
        var blank = await QueueAsync(admin.AccessToken, "lang=fi&q=%20%20");

        none.GetProperty("totalCount").GetInt32().ShouldBe(0);
        ProductsOf(none).ShouldBeEmpty();
        ProductsOf(blank).ShouldBe([ShoppingSeed.Milk], "a blank q is the plain draft queue");
    }

    [Fact]
    public async Task Search_AFoundHintlessProduct_CanBeRenamed_ThroughCatalogueHints()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var found = ProductsOf(await QueueAsync(admin.AccessToken, "lang=fi&q=basil")).ShouldHaveSingleItem();

        using var put = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{found}/catalogue-hints?lang=fi", new { fi = new { name = "Tuore basilika" } }, admin.AccessToken);

        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(put)).GetProperty("names").GetProperty("fi").GetString().ShouldBe("Tuore basilika");
        var again = await QueueAsync(admin.AccessToken, "lang=fi&q=" + Uri.EscapeDataString("tuore"));
        ProductsOf(again).ShouldBe([ShoppingSeed.Basil]);
    }

    [Fact]
    public async Task Search_NeedsAnAdmin_GuestIs401_ANonAdminIs403()
    {
        await StartBasketAsync();
        var (_, pro) = await AccountAsync();

        using var guest = await App.GetAsync($"{QueueUrl}?q=milk", null);
        using var nonAdmin = await App.GetAsync($"{QueueUrl}?q=milk", pro.AccessToken);

        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        nonAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(101, true)]
    [InlineData(100, false)]
    public async Task Search_QOver100Characters_Is400(int length, bool rejected)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync($"{QueueUrl}?lang=fi&q={new string('a', length)}", admin.AccessToken);

        if (rejected)
        {
            await response.ShouldBeValidationProblemAsync();
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Search_AMultiLineQ_Is400()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync($"{QueueUrl}?lang=fi&q=a%0Ab", admin.AccessToken);

        await response.ShouldBeValidationProblemAsync();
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
