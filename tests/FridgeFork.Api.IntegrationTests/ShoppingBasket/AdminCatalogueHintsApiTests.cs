using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The combined edit of one product from the shop-hint card: <c>PUT /admin/products/{id}/catalogue-hints</c> (names per
/// language, search terms per language, typical pack), its all-or-nothing write, the audit rows, and the effect on product
/// search and on the review queue (<c>terms</c> for every language).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class AdminCatalogueHintsApiTests(SqlServerFixture database) : BasketTestBase(database)
{
    private static string Url(Guid productId, string lang = "fi") => $"/api/v1/admin/products/{productId}/catalogue-hints?lang={lang}";

    private Task<HttpResponseMessage> PutAsync(string? token, Guid productId, object body, string lang = "fi") =>
        App.SendAsync(HttpMethod.Put, Url(productId, lang), body, token);

    private async Task<JsonElement> PutOkAsync(string token, Guid productId, object body, string lang = "fi")
    {
        using var response = await PutAsync(token, productId, body, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private Task<List<ProductTranslation>> TranslationsAsync(Guid productId) =>
        WithDbAsync(db => db.ProductTranslations.AsNoTracking().Where(t => t.ProductId == productId).OrderBy(t => t.Lang).ToListAsync(Token));

    private async Task<ProductTranslation> TranslationAsync(Guid productId, Language lang) =>
        (await TranslationsAsync(productId)).Single(t => t.Lang == lang);

    private static string? TermOf(JsonElement hint, string lang) =>
        hint.GetProperty("terms").GetProperty(lang) is { ValueKind: JsonValueKind.Object } term ? term.GetProperty("term").GetString() : null;

    private static string? TermStatusOf(JsonElement hint, string lang) =>
        hint.GetProperty("terms").GetProperty(lang) is { ValueKind: JsonValueKind.Object } term ? term.GetProperty("status").GetString() : null;

    // ---------------------------------------------------------------- names

    [Fact]
    public async Task Names_EnAndFiBecomeReviewed_BgSourceStaysSource_SynonymsUntouched()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(async db =>
        {
            foreach (var row in await db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Tomato).ToListAsync(Token))
            {
                row.Synonyms = [row.Lang + "-syn"];
                row.Status = row.Lang == Language.Bg ? TranslationStatus.Source : TranslationStatus.Machine;
            }

            await db.SaveChangesAsync(Token);
        });

        var json = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { bg = new { name = "  Домати " }, en = new { name = "Tomatoes" }, fi = new { name = "Tomaatit" } });

        var rows = await TranslationsAsync(ShoppingSeed.Tomato);
        var bg = rows.Single(r => r.Lang == Language.Bg);
        var en = rows.Single(r => r.Lang == Language.En);
        var fi = rows.Single(r => r.Lang == Language.Fi);
        (bg.Name, bg.Status).ShouldBe(("Домати", TranslationStatus.Source));
        (en.Name, en.Status).ShouldBe(("Tomatoes", TranslationStatus.Reviewed));
        (fi.Name, fi.Status).ShouldBe(("Tomaatit", TranslationStatus.Reviewed));
        bg.Synonyms.ShouldBe(["Bg-syn"]);
        en.Synonyms.ShouldBe(["En-syn"]);
        fi.Synonyms.ShouldBe(["Fi-syn"]);
        json.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Tomaatit");
        json.GetProperty("names").GetProperty("bg").GetString().ShouldBe("Домати");
        json.GetProperty("name").GetString().ShouldBe("Tomaatit");
    }

    [Fact]
    public async Task Names_AnEnglishSourceProduct_KeepsItsEnglishSource_AndBgBecomesReviewed()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(async db =>
        {
            foreach (var row in await db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Egg).ToListAsync(Token))
            {
                row.Status = row.Lang == Language.En ? TranslationStatus.Source : TranslationStatus.Machine;
            }

            await db.SaveChangesAsync(Token);
        });

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Egg, new { en = new { name = "Hen egg" }, bg = new { name = "Кокоше яйце" } }, "en");

        (await TranslationAsync(ShoppingSeed.Egg, Language.En)).ShouldSatisfyAllConditions(
            r => r.Name.ShouldBe("Hen egg"),
            r => r.Status.ShouldBe(TranslationStatus.Source));
        (await TranslationAsync(ShoppingSeed.Egg, Language.Bg)).Status.ShouldBe(TranslationStatus.Reviewed);
    }

    [Fact]
    public async Task Names_AMissingFinnishRow_IsCreatedByName_Reviewed_WithNoSynonyms()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(db => db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi).ExecuteDeleteAsync(Token));

        var json = await PutOkAsync(admin.AccessToken, ShoppingSeed.Salt, new { fi = new { name = "Merisuola" } });

        var fi = await TranslationAsync(ShoppingSeed.Salt, Language.Fi);
        (fi.Name, fi.Status).ShouldBe(("Merisuola", TranslationStatus.Reviewed));
        fi.Synonyms.ShouldBeEmpty();
        fi.ShopSearchTerm.ShouldBeNull();
        json.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Merisuola");
    }

    [Fact]
    public async Task Names_BlankOverlongMultiLineOrBidi_Is400()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var blank = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name = "   " } });
        using var tooLong = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name = new string('n', 101) } });
        using var multiLine = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name = "a\nb" } });
        using var bidi = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name = "a‮b" } });

        foreach (var response in new[] { blank, tooLong, multiLine, bidi })
        {
            await response.ShouldBeValidationProblemAsync();
        }

        (await TranslationAsync(ShoppingSeed.Tomato, Language.Fi)).Name.ShouldBe("Tomaatti");
        (await App.AuditAsync("products.names-updated")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Names_ANameOf100Characters_IsStored()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var name = new string('n', 100);

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name } });

        (await TranslationAsync(ShoppingSeed.Tomato, Language.Fi)).Name.ShouldBe(name);
    }

    // ---------------------------------------------------------------- name + term, missing rows

    [Fact]
    public async Task NameAndTermForAMissingLanguage_InOneCall_Succeeds()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(db => db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi).ExecuteDeleteAsync(Token));

        var json = await PutOkAsync(admin.AccessToken, ShoppingSeed.Salt, new { fi = new { name = "Suola", shopSearchTerm = "ruokasuola" } });

        var fi = await TranslationAsync(ShoppingSeed.Salt, Language.Fi);
        (fi.Name, fi.Status, fi.ShopSearchTerm, fi.ShopSearchTermStatus).ShouldBe(("Suola", TranslationStatus.Reviewed, "ruokasuola", ShopHintStatus.Draft));
        json.GetProperty("shopSearchTerm").GetString().ShouldBe("ruokasuola");
    }

    [Fact]
    public async Task ATermAloneForAMissingRow_Is409_AndNothingIsWritten_NotEvenOtherLanguagesNames()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(db => db.ProductTranslations.Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi).ExecuteDeleteAsync(Token));

        using var response = await PutAsync(admin.AccessToken, ShoppingSeed.Salt, new
        {
            en = new { name = "Table salt", shopSearchTerm = "salt" },
            bg = new { name = "Готварска сол" },
            fi = new { shopSearchTerm = "suola" },
            typicalPack = new { unit = "kilogram", amount = 1 },
        });

        (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("product-translation-missing");
        var rows = await TranslationsAsync(ShoppingSeed.Salt);
        rows.Select(r => r.Lang).ShouldBe([Language.Bg, Language.En]);
        rows.Single(r => r.Lang == Language.Bg).Name.ShouldBe("Сол");
        rows.Single(r => r.Lang == Language.En).Name.ShouldBe("Salt");
        rows.Single(r => r.Lang == Language.En).ShopSearchTerm.ShouldBeNull();
        (await WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.Id == ShoppingSeed.Salt).Select(p => p.TypicalPack).SingleAsync(Token))).ShouldBeNull();
        (await App.AuditAsync("products.names-updated")).ShouldBeEmpty();
        (await App.AuditAsync("products.shop-hints-reviewed")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- terms

    [Fact]
    public async Task Terms_InAllThreeLanguages_AreDraftsWithoutApprove_AndReviewedWithIt()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        var draft = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new
        {
            bg = new { shopSearchTerm = "домати" },
            en = new { shopSearchTerm = "tomatoes" },
            fi = new { shopSearchTerm = "tomaatit" },
        });
        var drafts = await TranslationsAsync(ShoppingSeed.Tomato);
        var reviewed = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new
        {
            bg = new { shopSearchTerm = "домати" },
            en = new { shopSearchTerm = "tomatoes" },
            fi = new { shopSearchTerm = "tomaatit" },
            approve = true,
        });
        var approved = await TranslationsAsync(ShoppingSeed.Tomato);

        drafts.ShouldAllBe(r => r.ShopSearchTermStatus == ShopHintStatus.Draft);
        drafts.Select(r => r.ShopSearchTerm).ShouldBe(["домати", "tomatoes", "tomaatit"]);
        approved.ShouldAllBe(r => r.ShopSearchTermStatus == ShopHintStatus.Reviewed);
        foreach (var (json, status) in new[] { (draft, "draft"), (reviewed, "reviewed") })
        {
            TermStatusOf(json, "bg").ShouldBe(status);
            TermStatusOf(json, "en").ShouldBe(status);
            TermStatusOf(json, "fi").ShouldBe(status);
        }

        TermOf(reviewed, "bg").ShouldBe("домати");
        TermOf(reviewed, "en").ShouldBe("tomatoes");
        TermOf(reviewed, "fi").ShouldBe("tomaatit");
    }

    [Fact]
    public async Task Approve_WithAnEmptyLanguageObject_PromotesTheExistingTerm_AndLeavesTheOthersAlone()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Tomato, Language.En, "tomato", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "tomaatti", ShopHintStatus.Draft);

        var json = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { en = new { }, approve = true });

        (await TranslationAsync(ShoppingSeed.Tomato, Language.En)).ShopSearchTermStatus.ShouldBe(ShopHintStatus.Reviewed);
        (await TranslationAsync(ShoppingSeed.Tomato, Language.En)).ShopSearchTerm.ShouldBe("tomato");
        (await TranslationAsync(ShoppingSeed.Tomato, Language.Fi)).ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        TermStatusOf(json, "en").ShouldBe("reviewed");
        TermStatusOf(json, "fi").ShouldBe("draft");
    }

    [Fact]
    public async Task RemoveShopSearchTerm_ClearsTermAndStatus_OfThatLanguageOnly()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Tomato, Language.En, "tomato", ShopHintStatus.Reviewed);
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "tomaatti", ShopHintStatus.Reviewed);

        var json = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { en = new { removeShopSearchTerm = true } });

        var en = await TranslationAsync(ShoppingSeed.Tomato, Language.En);
        (en.ShopSearchTerm, en.ShopSearchTermStatus).ShouldBe((null, null));
        (await TranslationAsync(ShoppingSeed.Tomato, Language.Fi)).ShopSearchTerm.ShouldBe("tomaatti");
        json.GetProperty("terms").GetProperty("en").ValueKind.ShouldBe(JsonValueKind.Null);
        TermOf(json, "fi").ShouldBe("tomaatti");
    }

    [Fact]
    public async Task Pack_CanBeSet_ApprovedWithTheTerm_AndCleared()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        var set = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { typicalPack = new { unit = "gram", amount = 400 } });
        set.GetProperty("typicalPackStatus").GetString().ShouldBe("draft");
        var approved = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { approve = true });
        approved.GetProperty("typicalPackStatus").GetString().ShouldBe("reviewed");
        var cleared = await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { removeTypicalPack = true });

        cleared.GetProperty("typicalPack").ValueKind.ShouldBe(JsonValueKind.Null);
        cleared.GetProperty("typicalPackStatus").ValueKind.ShouldBe(JsonValueKind.Null);
        (await WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.Id == ShoppingSeed.Tomato).Select(p => p.TypicalPack).SingleAsync(Token))).ShouldBeNull();
    }

    [Fact]
    public async Task Synonyms_AreNeverChanged_ByAnEditOfNamesAndTerms()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(async db =>
        {
            (await db.ProductTranslations.SingleAsync(t => t.ProductId == ShoppingSeed.Milk && t.Lang == Language.Fi, Token)).Synonyms = ["piimä", "maitojuoma"];
            await db.SaveChangesAsync(Token);
        });

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Milk, new { fi = new { name = "Täysmaito", shopSearchTerm = "täysmaito" }, approve = true });

        (await TranslationAsync(ShoppingSeed.Milk, Language.Fi)).Synonyms.ShouldBe(["piimä", "maitojuoma"]);
    }

    // ---------------------------------------------------------------- 404 / 400

    [Fact]
    public async Task UnknownProduct_Is404_UnknownLang_Is400_AndNeitherIsAudited()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var unknown = await PutAsync(admin.AccessToken, Guid.NewGuid(), new { fi = new { name = "Joku" } });
        using var badLang = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { name = "Joku" } }, "xx");
        using var empty = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { });
        using var emptyLang = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { bg = new { } });
        using var termAndRemove = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { fi = new { shopSearchTerm = "x", removeShopSearchTerm = true } });
        using var packAndRemove = await PutAsync(admin.AccessToken, ShoppingSeed.Tomato, new { typicalPack = new { unit = "gram", amount = 1 }, removeTypicalPack = true });

        await unknown.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        badLang.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await empty.ShouldBeValidationProblemAsync();
        await emptyLang.ShouldBeValidationProblemAsync();
        await termAndRemove.ShouldBeValidationProblemAsync();
        await packAndRemove.ShouldBeValidationProblemAsync();
        (await App.AuditAsync("products.names-updated")).ShouldBeEmpty();
        (await App.AuditAsync("products.shop-hints-reviewed")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- audit

    [Fact]
    public async Task Audit_NamesUpdated_HoldsOldAndNewPerLanguage_AndShopHintsReviewedIsWritten()
    {
        await StartBasketAsync();
        var (adminUser, admin) = await AdminAsync();

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new
        {
            en = new { name = "Tomatoes", shopSearchTerm = "tomatoes" },
            fi = new { name = "Tomaatit" },
            approve = true,
        });

        var names = (await App.AuditAsync("products.names-updated")).ShouldHaveSingleItem();
        names.ActorId.ShouldBe(adminUser.Id);
        names.TargetType.ShouldBe("Product");
        names.TargetId.ShouldBe(ShoppingSeed.Tomato.ToString());
        names.DetailsJson.ShouldNotBeNull().ShouldNotContain(adminUser.Email);
        using var details = JsonDocument.Parse(names.DetailsJson);
        details.RootElement.GetProperty("en").GetProperty("old").GetString().ShouldBe("Tomato");
        details.RootElement.GetProperty("en").GetProperty("new").GetString().ShouldBe("Tomatoes");
        details.RootElement.GetProperty("fi").GetProperty("old").GetString().ShouldBe("Tomaatti");
        details.RootElement.GetProperty("fi").GetProperty("new").GetString().ShouldBe("Tomaatit");
        details.RootElement.TryGetProperty("bg", out _).ShouldBeFalse("Bulgarian was not edited");

        var hints = (await App.AuditAsync("products.shop-hints-reviewed")).ShouldHaveSingleItem();
        hints.ActorId.ShouldBe(adminUser.Id);
        hints.TargetId.ShouldBe(ShoppingSeed.Tomato.ToString());
        hints.DetailsJson.ShouldNotBeNull().ShouldContain("tomatoes");
    }

    [Fact]
    public async Task Audit_ATermOnlyEdit_WritesNoNamesRow_AndANameOnlyEdit_WritesNoHintsRow()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new { en = new { shopSearchTerm = "tomato" } });
        (await App.AuditAsync("products.names-updated")).ShouldBeEmpty();
        (await App.AuditAsync("products.shop-hints-reviewed")).Count.ShouldBe(1);

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Basil, new { en = new { name = "Sweet basil" } });
        (await App.AuditAsync("products.names-updated")).Count.ShouldBe(1);
        (await App.AuditAsync("products.shop-hints-reviewed")).Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- the effect

    [Fact]
    public async Task AfterTheEdit_ProductSearchFindsTheNewName_AndTheQueueShowsNamesAndTermsOfEveryLanguage()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        using var before = await App.GetAsync("/api/v1/products?search=kirsikka&lang=fi", admin.AccessToken);
        (await TestApp.JsonAsync(before)).GetProperty("items").GetArrayLength().ShouldBe(0);

        await PutOkAsync(admin.AccessToken, ShoppingSeed.Tomato, new
        {
            fi = new { name = "Kirsikkatomaatti", shopSearchTerm = "kirsikkatomaatti" },
            en = new { shopSearchTerm = "cherry tomato" },
        });

        using var search = await App.GetAsync("/api/v1/products?search=kirsikka&lang=fi", admin.AccessToken);
        var items = (await TestApp.JsonAsync(search)).GetProperty("items").EnumerateArray().ToList();
        items.ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(ShoppingSeed.Tomato);
        using var queue = await App.GetAsync("/api/v1/admin/shop-hints?lang=fi", admin.AccessToken);
        var row = (await TestApp.JsonAsync(queue)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == ShoppingSeed.Tomato);
        row.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Kirsikkatomaatti");
        row.GetProperty("name").GetString().ShouldBe("Kirsikkatomaatti");
        TermOf(row, "fi").ShouldBe("kirsikkatomaatti");
        TermOf(row, "en").ShouldBe("cherry tomato");
        row.GetProperty("terms").GetProperty("bg").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheQueueAndTheReviewEndpoint_BothReturnTerms()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await SetTermAsync(ShoppingSeed.Milk, Language.En, "milk", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "maito", ShopHintStatus.Draft);

        using var queue = await App.GetAsync("/api/v1/admin/shop-hints?lang=fi", admin.AccessToken);
        using var review = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{ShoppingSeed.Milk}/shop-hints", new { lang = "fi", approve = true }, admin.AccessToken);

        var row = (await TestApp.JsonAsync(queue)).GetProperty("items").EnumerateArray().Single();
        TermOf(row, "en").ShouldBe("milk");
        TermOf(row, "fi").ShouldBe("maito");
        var reviewed = await TestApp.JsonAsync(review);
        TermOf(reviewed, "en").ShouldBe("milk");
        TermStatusOf(reviewed, "fi").ShouldBe("reviewed");
    }

    // ---------------------------------------------------------------- access

    [Fact]
    public async Task Access_AnonymousIs401_UserAndProAre403_AnAdminWithoutAnAuthenticatorGetsNoSession()
    {
        await StartBasketAsync();
        var (_, user) = await AccountAsync(Roles.User);
        var (_, pro) = await AccountAsync(Roles.Pro);
        var body = new { fi = new { name = "Tomaatit" } };
        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var loginJson = await TestApp.JsonAsync(login);
        loginJson.GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        var challenge = loginJson.GetProperty("challenge").GetProperty("token").GetString()!;

        using var anonymous = await PutAsync(null, ShoppingSeed.Tomato, body);
        using var asUser = await PutAsync(user.AccessToken, ShoppingSeed.Tomato, body);
        using var asPro = await PutAsync(pro.AccessToken, ShoppingSeed.Tomato, body);
        using var withChallenge = await PutAsync(challenge, ShoppingSeed.Tomato, body);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        asUser.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        asPro.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        withChallenge.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "a 2FA challenge token opens nothing");
        (await TranslationAsync(ShoppingSeed.Tomato, Language.Fi)).Name.ShouldBe("Tomaatti");
    }
}
