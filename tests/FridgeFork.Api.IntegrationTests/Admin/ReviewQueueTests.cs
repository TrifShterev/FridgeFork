using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>GET /admin/review-queue: filters, counts, paging, and the enum parameters.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ReviewQueueTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Queue = "/api/v1/admin/review-queue";

    private SeededRecipe _greekStarter = null!;
    private SeededRecipe _bulgarianMain = null!;
    private SeededRecipe _enReviewedOnly = null!;
    private SeededRecipe _visible = null!;

    /// <summary>
    /// Four catalogue recipes: two with EN and FI both Draft, one with EN Reviewed and FI Draft, one fully reviewed.
    /// EN: 2 draft, 2 reviewed. FI: 3 draft, 1 reviewed.
    /// </summary>
    private async Task<string> StartSeededAsync()
    {
        await StartAsync(async db =>
        {
            _greekStarter = await CatalogueSeed.AddRecipeAsync(db, "greek-salad", cuisine: "greek", course: Course.Starter);
            _bulgarianMain = await CatalogueSeed.AddRecipeAsync(db, "kapama");
            _enReviewedOnly = await CatalogueSeed.AddRecipeAsync(db, "moussaka", en: TranslationStatus.Reviewed);
            _visible = await CatalogueSeed.AddRecipeAsync(db, "banitsa", TranslationStatus.Reviewed, TranslationStatus.Reviewed, course: Course.Dessert);
        });
        return (await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin))).AccessToken;
    }

    private async Task<JsonElement> QueueAsync(string token, string query = "")
    {
        using var response = await App.GetAsync(Queue + query, token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, query);
        return await TestApp.JsonAsync(response);
    }

    private static string[] Slugs(JsonElement queue) => [.. queue.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()!)];

    [Fact]
    public async Task Queue_ListsEveryCatalogueRecipe_ByBulgarianTitle_WithTheTranslationsAndStatusCounts()
    {
        var token = await StartSeededAsync();

        var queue = await QueueAsync(token);

        queue.GetProperty("totalCount").GetInt32().ShouldBe(4);
        queue.GetProperty("page").GetInt32().ShouldBe(1);
        queue.GetProperty("pageSize").GetInt32().ShouldBe(25);
        // "Рецепта banitsa" < "... greek-salad" < "... kapama" < "... moussaka"
        Slugs(queue).ShouldBe(["banitsa", "greek-salad", "kapama", "moussaka"]);
        var counts = queue.GetProperty("counts");
        counts.GetProperty("draft").GetInt32().ShouldBe(5);
        counts.GetProperty("reviewed").GetInt32().ShouldBe(3);
        counts.GetProperty("machine").GetInt32().ShouldBe(0);
        var first = queue.GetProperty("items")[0];
        first.GetProperty("titleBg").GetString().ShouldBe("Рецепта banitsa");
        first.GetProperty("translations").EnumerateArray().Select(t => t.GetProperty("lang").GetString()).ShouldBe(["en", "fi"]);
        first.GetProperty("translations")[0].GetProperty("status").GetString().ShouldBe("reviewed");
    }

    [Fact]
    public async Task Queue_FiltersByTheStatusOfALanguage()
    {
        var token = await StartSeededAsync();

        var enDraft = await QueueAsync(token, "?reviewLang=en&status=draft");
        var fiDraft = await QueueAsync(token, "?reviewLang=fi&status=draft");
        var anyReviewed = await QueueAsync(token, "?status=reviewed");

        Slugs(enDraft).ShouldBe(["greek-salad", "kapama"]);
        Slugs(fiDraft).ShouldBe(["greek-salad", "kapama", "moussaka"]);
        Slugs(anyReviewed).ShouldBe(["banitsa", "moussaka"]);
    }

    [Fact]
    public async Task Queue_CountsIgnoreTheStatusFilter_SoTheTabsKeepTheirNumbers()
    {
        var token = await StartSeededAsync();

        var queue = await QueueAsync(token, "?reviewLang=en&status=draft");

        var counts = queue.GetProperty("counts");
        counts.GetProperty("draft").GetInt32().ShouldBe(2);
        counts.GetProperty("reviewed").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Queue_FiltersByCourse_Cuisine_Classification_AndSearch()
    {
        var token = await StartSeededAsync();

        Slugs(await QueueAsync(token, "?course=starter")).ShouldBe(["greek-salad"]);
        Slugs(await QueueAsync(token, "?cuisine=greek")).ShouldBe(["greek-salad"]);
        Slugs(await QueueAsync(token, "?classification=suggested")).Length.ShouldBe(4);
        Slugs(await QueueAsync(token, "?classification=confirmed")).ShouldBeEmpty();
        Slugs(await QueueAsync(token, "?search=KAPAMA")).ShouldBe(["kapama"], "the search ignores case");
        Slugs(await QueueAsync(token, "?search=" + Uri.EscapeDataString("рецепта moussaka"))).ShouldBe(["moussaka"], "any title is searched");
    }

    [Fact]
    public async Task Queue_SearchTreatsWildcardCharactersAsText()
    {
        var token = await StartSeededAsync();

        Slugs(await QueueAsync(token, "?search=" + Uri.EscapeDataString("%"))).ShouldBeEmpty();
        Slugs(await QueueAsync(token, "?search=" + Uri.EscapeDataString("_"))).ShouldBeEmpty();
        Slugs(await QueueAsync(token, "?search=" + Uri.EscapeDataString("[a-z]"))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Queue_Pages()
    {
        var token = await StartSeededAsync();

        var first = await QueueAsync(token, "?pageSize=3&page=1");
        var second = await QueueAsync(token, "?pageSize=3&page=2");

        first.GetProperty("totalCount").GetInt32().ShouldBe(4);
        Slugs(first).Length.ShouldBe(3);
        Slugs(second).ShouldBe(["moussaka"]);
        second.GetProperty("page").GetInt32().ShouldBe(2);
    }

    [Theory]
    [InlineData("?page=0", "page")]
    [InlineData("?pageSize=0", "pageSize")]
    [InlineData("?pageSize=101", "pageSize")]
    [InlineData("?search=" + "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "search")]
    [InlineData("?cuisine=Not%20A%20Code", "cuisine")]
    [InlineData("?cuisine=bulgarian%0A", "cuisine")] // a trailing line feed is not a cuisine code
    public async Task Queue_ValidatesItsParameters_With400(string query, string field)
    {
        var token = await StartSeededAsync();

        using var response = await App.GetAsync(Queue + query, token);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(field);
    }

    [Fact]
    public async Task Queue_AnEnglishSourceRecipe_ReturnsItsSourceLanguageAndTitle_AndListsBgAndFiAsTheReviewables()
    {
        await StartAsync(async db =>
        {
            await CatalogueSeed.AddEnglishSourceRecipeAsync(db, "lemon-pasta");
        });
        var token = (await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin))).AccessToken;

        var queue = await QueueAsync(token, "?reviewLang=bg&status=draft");

        var item = queue.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("slug").GetString().ShouldBe("lemon-pasta");
        item.GetProperty("sourceLang").GetString().ShouldBe("en");
        item.GetProperty("sourceTitle").GetString().ShouldBe("Recipe lemon-pasta");
        // The source row is never listed as a translation to review: only bg and fi are.
        item.GetProperty("translations").EnumerateArray().Select(t => t.GetProperty("lang").GetString()).ShouldBe(["bg", "fi"]);
        Slugs(queue).ShouldBe(["lemon-pasta"], "a Bulgarian draft is what reviewLang=bg with status=draft finds");
    }

    // ---------------------------------------------------------------- enum parameters (camelCase wire names)

    [Theory]
    [InlineData("status", "draft")]
    [InlineData("status", "reviewed")]
    [InlineData("status", "source")]
    [InlineData("status", "machine")]
    [InlineData("status", "Draft")]
    [InlineData("reviewLang", "bg")]  // bg is reviewed on English-source recipes
    [InlineData("reviewLang", "en")]
    [InlineData("reviewLang", "fi")]
    [InlineData("reviewLang", "EN")]
    [InlineData("course", "starter")]
    [InlineData("course", "dessert")]
    [InlineData("classification", "unclassified")]
    [InlineData("classification", "suggested")]
    [InlineData("classification", "confirmed")]
    public async Task Queue_AcceptsTheDocumentedEnumValues(string name, string value)
    {
        var token = await StartSeededAsync();

        using var response = await App.GetAsync($"{Queue}?{name}={value}", token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("status", "bogus")]
    [InlineData("status", "1")]
    [InlineData("status", "approved")]
    [InlineData("reviewLang", "xx")]
    [InlineData("reviewLang", "english")]
    [InlineData("course", "lunch")]
    [InlineData("course", "0")]
    [InlineData("classification", "maybe")]
    public async Task Queue_RejectsAnUnknownEnumValue_With400Validation_NamingTheParameter(string name, string value)
    {
        var token = await StartSeededAsync();

        using var response = await App.GetAsync($"{Queue}?{name}={value}", token);

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain(name);
    }

    [Fact]
    public async Task Queue_TheEnumErrorMessage_ListsTheAcceptedValues()
    {
        var token = await StartSeededAsync();

        using var response = await App.GetAsync($"{Queue}?status=bogus", token);

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        var message = body.GetProperty("errors").GetProperty("status")[0].GetString()!;
        message.ShouldContain("draft");
        message.ShouldContain("reviewed");
    }

    [Theory]
    [InlineData("category", "dairyAndEggs", HttpStatusCode.OK)]
    [InlineData("category", "vegetables", HttpStatusCode.OK)]
    [InlineData("category", "meatAndFish", HttpStatusCode.OK)]
    [InlineData("category", "pantry", HttpStatusCode.OK)]
    [InlineData("category", "unclassified", HttpStatusCode.OK)]
    [InlineData("category", "DairyAndEggs", HttpStatusCode.OK)]
    [InlineData("category", "dairy", HttpStatusCode.BadRequest)]
    [InlineData("category", "dairy-and-eggs", HttpStatusCode.BadRequest)]
    [InlineData("category", "0", HttpStatusCode.BadRequest)]
    public async Task Products_CategoryAcceptsTheCamelCaseWireNames_AndRejectsTheRest(string name, string value, HttpStatusCode expected)
    {
        await StartAsync();

        using var response = await App.GetAsync($"/api/v1/products?{name}={value}");

        response.StatusCode.ShouldBe(expected);
        if (expected == HttpStatusCode.BadRequest)
        {
            (await response.ShouldBeValidationProblemAsync()).ShouldContain("category");
        }
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("xx")]
    [InlineData("bg")]
    [InlineData("0")]
    public async Task SaveTranslation_RejectsAnUnknownOrSourceLanguageInTheRoute_With400(string lang)
    {
        var token = await StartSeededAsync();

        using var response = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{_greekStarter.Id}/translations/{lang}", new { title = "x", approve = false }, token,
            headers: new Dictionary<string, string> { ["If-Match"] = "\"AAAAAAAAAAE\"" });

        (await response.ShouldBeValidationProblemAsync()).Length.ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    [InlineData("EN")]
    public async Task SaveTranslation_AcceptsEnAndFiInTheRoute(string lang)
    {
        var token = await StartSeededAsync();
        var etag = await EtagAsync(token, _greekStarter.Id, lang.ToLowerInvariant());

        using var response = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{_greekStarter.Id}/translations/{lang}", new { title = "Fine", approve = false }, token,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<string> EtagAsync(string token, Guid recipeId, string lang)
    {
        using var response = await App.GetAsync($"/api/v1/admin/recipes/{recipeId}", token);
        var recipe = await TestApp.JsonAsync(response);
        return recipe.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == lang).GetProperty("etag").GetString()!;
    }

    [Fact]
    public async Task Preview_CountsWhatAnApprovalWouldChange_AndChangesNothing()
    {
        var token = await StartSeededAsync();

        using var all = await App.PostAsync("/api/v1/admin/translations/preview", new { action = "approve", scope = "all", langs = new[] { "en", "fi" } }, token);
        using var enOnly = await App.PostAsync("/api/v1/admin/translations/preview", new { action = "approve", scope = "all", langs = new[] { "en" } }, token);
        using var unapprove = await App.PostAsync("/api/v1/admin/translations/preview", new { action = "unapprove", scope = "all", langs = new[] { "en", "fi" } }, token);

        (await TestApp.JsonAsync(all)).GetProperty("count").GetInt32().ShouldBe(5);
        (await TestApp.JsonAsync(enOnly)).GetProperty("count").GetInt32().ShouldBe(2);
        (await TestApp.JsonAsync(unapprove)).GetProperty("count").GetInt32().ShouldBe(3);
        (await App.AuditAsync("translations.approve")).ShouldBeEmpty();
    }
}
