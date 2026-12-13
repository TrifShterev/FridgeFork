using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The Phase 2 guest endpoints through the real pipeline, on an in-memory catalogue (no database):
/// product search, suggestions, the recipe page, localized titles and camelCase validation keys.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class GuestEndpointTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    private const string ValidationType = "https://fridgefork.app/problems/validation";
    private const string NotFoundType = "https://fridgefork.app/problems/not-found";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string FridgeJson(params Guid[] ids) =>
        JsonSerializer.Serialize(new { items = ids.Select(id => new { productId = id }) });

    private static readonly Guid[] ThreeProducts = [GuestCatalogue.Tomato, GuestCatalogue.Basil, GuestCatalogue.Garlic];

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> PostSuggestionsAsync(string json, string query = "")
    {
        using var client = factory.CreateClient();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync("/api/v1/suggestions" + query, content, Token);
    }

    private async Task<HttpResponseMessage> GetAsync(string url)
    {
        using var client = factory.CreateClient();
        return await client.GetAsync(url, Token);
    }

    private static string[] Names(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!)];

    private static async Task ShouldBeValidationProblemAsync(HttpResponseMessage response, params string[] keys)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var json = await ReadJsonAsync(response);
        json.GetProperty("type").GetString().ShouldBe(ValidationType);
        json.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        json.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe(keys, ignoreOrder: true);
    }

    // ---- product search

    [Fact]
    public async Task Products_Search_FindsByPrefixInTheRequestLanguage()
    {
        using var response = await GetAsync("/api/v1/products?search=tom&lang=fi");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Content-Language").ShouldBe("fi");
        Names(await ReadJsonAsync(response)).ShouldBe(["tomaatti"]);
    }

    [Fact]
    public async Task Products_Search_IsAccentAndCaseInsensitive()
    {
        using var response = await GetAsync("/api/v1/products?search=TOMAA&lang=fi");

        Names(await ReadJsonAsync(response)).ShouldBe(["tomaatti"]);
    }

    [Fact]
    public async Task Products_Search_ReportsTheMatchedSynonym()
    {
        using var response = await GetAsync("/api/v1/products?search=" + Uri.EscapeDataString("помид") + "&lang=bg");

        var item = (await ReadJsonAsync(response)).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        item.GetProperty("name").GetString().ShouldBe("домат");
        item.GetProperty("matchedSynonym").GetString().ShouldBe("помидор");
        item.GetProperty("id").GetGuid().ShouldBe(GuestCatalogue.Tomato);
        item.GetProperty("category").GetString().ShouldBe("vegetables");
    }

    [Fact]
    public async Task Products_Search_WithoutAQuery_ListsByUsage_AndFlagsPantryStaples()
    {
        using var response = await GetAsync("/api/v1/products?lang=en");

        var json = await ReadJsonAsync(response);
        // tomato is in two listed recipes; garlic only in recipes that are not listed.
        Names(json).ShouldBe(["tomato", "basil", "cheese", "egg", "salt", "garlic"]);
        json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "salt")
            .GetProperty("isPantryStaple").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Products_Search_CategoryAndLimit()
    {
        using var byCategory = await GetAsync("/api/v1/products?category=dairyAndEggs&lang=en");
        using var limited = await GetAsync("/api/v1/products?limit=2&lang=en");

        Names(await ReadJsonAsync(byCategory)).ShouldBe(["cheese", "egg"]);
        Names(await ReadJsonAsync(limited)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task Products_Search_NoMatch_IsAnEmptyList()
    {
        using var response = await GetAsync("/api/v1/products?search=zzz");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Names(await ReadJsonAsync(response)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=51", "limit")]
    [InlineData("limit=-3", "limit")]
    [InlineData("search=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "search")]
    public async Task Products_Search_InvalidInput_Is400WithCamelCaseKeys(string query, string key)
    {
        using var response = await GetAsync("/api/v1/products?" + query);

        await ShouldBeValidationProblemAsync(response, key);
    }

    [Fact]
    public async Task Products_Search_UnknownCategory_Is400()
    {
        using var response = await GetAsync("/api/v1/products?category=banana");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    // ---- suggestions

    [Fact]
    public async Task Suggestions_ThreeProducts_GiveRecipesAndNoMenus()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(ThreeProducts), "?lang=en");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        var json = await ReadJsonAsync(response);
        json.GetProperty("gate").GetString().ShouldBe("recipes");
        json.GetProperty("source").GetString().ShouldBe("local");
        json.GetProperty("productCount").GetInt32().ShouldBe(3);
        json.GetProperty("recipes").GetArrayLength().ShouldBe(2);
        json.GetProperty("menus").GetArrayLength().ShouldBe(0);
        json.GetProperty("ignoredProductIds").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Suggestions_OnlyListedRecipesAppear_NotDraftsOrPending()
    {
        using var response = await PostSuggestionsAsync(FridgeJson([.. ThreeProducts, GuestCatalogue.Cheese]), "?lang=en");

        var slugs = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray().Select(r => r.GetProperty("slug").GetString()).ToList();

        slugs.ShouldBe([GuestCatalogue.SoupSlug, GuestCatalogue.UserPastaSlug], ignoreOrder: true);
        slugs.ShouldNotContain(GuestCatalogue.DraftSlug);
        slugs.ShouldNotContain(GuestCatalogue.PendingSlug);
    }

    [Theory]
    [InlineData("bg", "Доматена супа", "bg")]
    [InlineData("en", "Tomato soup", "en")]
    [InlineData("fi", "Tomaattikeitto", "fi")]
    public async Task Suggestions_TitlesAreLocalized(string lang, string title, string cardLanguage)
    {
        using var response = await PostSuggestionsAsync(FridgeJson(ThreeProducts), "?lang=" + lang);

        var soup = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.SoupSlug);
        soup.GetProperty("title").GetString().ShouldBe(title);
        soup.GetProperty("language").GetString().ShouldBe(cardLanguage);
        response.Header("Content-Language").ShouldBe(lang);
    }

    [Fact]
    public async Task Suggestions_TitleFollowsAcceptLanguage_WhenThereIsNoQuery()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/suggestions")
        {
            Content = new StringContent(FridgeJson(ThreeProducts), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Accept-Language", "fi-FI,fi;q=0.9,en;q=0.5");

        using var response = await client.SendAsync(request, Token);

        var soup = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.SoupSlug);
        soup.GetProperty("title").GetString().ShouldBe("Tomaattikeitto");
    }

    [Fact]
    public async Task Suggestions_AUserRecipeWithoutAFinnishTranslation_IsShownInItsSourceLanguage()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(ThreeProducts), "?lang=fi");

        var web = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.UserPastaSlug);
        web.GetProperty("language").GetString().ShouldBe("bg");
        web.GetProperty("title").GetString().ShouldBe("Паста от мрежата");
        web.GetProperty("origin").GetString().ShouldBe("user");
    }

    [Fact]
    public async Task Suggestions_AUserRecipeShowsItsMachineTranslation_WhenRequested()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(ThreeProducts), "?lang=en");

        var web = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.UserPastaSlug);
        web.GetProperty("language").GetString().ShouldBe("en");
        web.GetProperty("title").GetString().ShouldBe("Pasta from the web");
    }

    [Fact]
    public async Task Suggestions_TwoProducts_AreAHint_WithEmptyLists()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(GuestCatalogue.Tomato, GuestCatalogue.Basil));

        var json = await ReadJsonAsync(response);
        json.GetProperty("gate").GetString().ShouldBe("hint");
        json.GetProperty("recipes").GetArrayLength().ShouldBe(0);
        json.GetProperty("menus").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Suggestions_SixProducts_AreTheMenuGate_EvenWhenNoMenuCanBeBuilt()
    {
        using var response = await PostSuggestionsAsync(
            FridgeJson(GuestCatalogue.Tomato, GuestCatalogue.Basil, GuestCatalogue.Garlic, GuestCatalogue.Cheese, GuestCatalogue.Egg, GuestCatalogue.Salt));

        var json = await ReadJsonAsync(response);
        json.GetProperty("gate").GetString().ShouldBe("recipesAndMenus");
        json.GetProperty("productCount").GetInt32().ShouldBe(6);
        json.GetProperty("menus").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Suggestions_UnknownProductIds_AreIgnoredAndNotCounted()
    {
        var stale = Guid.Parse("deadbeef-0000-0000-0000-00000000000a");

        using var response = await PostSuggestionsAsync(FridgeJson([.. ThreeProducts, stale]));

        var json = await ReadJsonAsync(response);
        json.GetProperty("productCount").GetInt32().ShouldBe(3);
        json.GetProperty("ignoredProductIds").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([stale]);
    }

    [Fact]
    public async Task Suggestions_PantryStapleIsNeverMissingOrUsed()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(GuestCatalogue.Tomato, GuestCatalogue.Egg, GuestCatalogue.Salt), "?lang=en");

        var soup = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.SoupSlug);
        soup.GetProperty("coverage").GetDouble().ShouldBe(1d);
        soup.GetProperty("missing").GetArrayLength().ShouldBe(0);
        soup.GetProperty("usedProductIds").EnumerateArray().Select(e => e.GetGuid()).ShouldNotContain(GuestCatalogue.Salt);
    }

    [Fact]
    public async Task Suggestions_MissingNames_FollowTheLanguageTheCardIsServedIn()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(GuestCatalogue.Tomato, GuestCatalogue.Basil, GuestCatalogue.Garlic), "?lang=fi");

        var web = (await ReadJsonAsync(response)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.UserPastaSlug);
        // The card is served in bg (no Finnish translation), so its missing names are bg too.
        web.GetProperty("missing").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("сирене");

        using var finnish = await PostSuggestionsAsync(FridgeJson(GuestCatalogue.Tomato, GuestCatalogue.Egg, GuestCatalogue.Garlic), "?lang=fi");
        var soup = (await ReadJsonAsync(finnish)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == GuestCatalogue.SoupSlug);
        soup.GetProperty("missing").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Suggestions_EmptyProductId_Is400_WithTheCamelCasePath()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(GuestCatalogue.Tomato, Guid.Empty));

        await ShouldBeValidationProblemAsync(response, "items[1].productId");
    }

    [Fact]
    public async Task Suggestions_ValidationMessage_NamesTheFieldAsTheJsonDoes()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(Guid.Empty), "?lang=en");

        var json = await ReadJsonAsync(response);
        json.GetProperty("errors").GetProperty("items[0].productId").EnumerateArray().Single().GetString()
            .ShouldNotBeNull().ShouldContain("productId");
    }

    [Fact]
    public async Task Suggestions_MoreThanOneHundredItems_Is400_OnItems()
    {
        var tooMany = Enumerable.Range(1, 101).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();

        using var response = await PostSuggestionsAsync(FridgeJson(tooMany));

        await ShouldBeValidationProblemAsync(response, "items");
    }

    [Fact]
    public async Task Suggestions_ExactlyOneHundredItems_IsAccepted()
    {
        var hundred = Enumerable.Range(1, 100).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();

        using var response = await PostSuggestionsAsync(FridgeJson(hundred));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("""{"unit":"gram","amount":-1}""", "items[0].quantity.amount")]
    [InlineData("""{"unit":"gram","amount":5,"amountMax":2}""", "items[0].quantity.amountMax")]
    [InlineData("""{"unit":"gram","amountMax":2}""", "items[0].quantity.amountMax")]
    [InlineData("""{"unit":"toTaste","amount":1}""", "items[0].quantity.amount")]
    [InlineData("""{"unit":"gram","amount":100001}""", "items[0].quantity.amount")]
    public async Task Suggestions_InvalidQuantity_Is400_WithTheQuantityPath(string quantity, string key)
    {
        var body = $$"""{"items":[{"productId":"{{GuestCatalogue.Tomato}}","quantity":{{quantity}}}]}""";

        using var response = await PostSuggestionsAsync(body);

        await ShouldBeValidationProblemAsync(response, key);
    }

    [Theory]
    [InlineData("""{"unit":"gram","amount":200}""")]
    [InlineData("""{"unit":"tablespoon","amount":2,"amountMax":3}""")]
    [InlineData("""{"unit":"toTaste"}""")]
    public async Task Suggestions_ValidQuantity_IsAccepted(string quantity)
    {
        var body = $$"""{"items":[{"productId":"{{GuestCatalogue.Tomato}}","quantity":{{quantity}}}]}""";

        using var response = await PostSuggestionsAsync(body);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Suggestions_ValidationTitle_IsLocalized()
    {
        using var response = await PostSuggestionsAsync(FridgeJson(Guid.Empty), "?lang=fi");

        (await ReadJsonAsync(response)).GetProperty("title").GetString().ShouldBe("Jotkin kentät eivät ole kelvollisia.");
    }

    [Fact]
    public async Task Suggestions_NotJson_Is4xxProblemDetails_NeverA500()
    {
        using var client = factory.CreateClient();
        using var content = new StringContent("{ not json", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/v1/suggestions", content, Token);

        ((int)response.StatusCode).ShouldBeInRange(400, 499);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    // ---- recipe page

    [Theory]
    [InlineData("bg", "Доматена супа", "bg")]
    [InlineData("en", "Tomato soup", "en")]
    [InlineData("fi", "Tomaattikeitto", "fi")]
    public async Task Recipe_TitleAndIngredientsAreLocalized(string lang, string title, string contentLanguage)
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang={lang}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Content-Language").ShouldBe(contentLanguage);
        var json = await ReadJsonAsync(response);
        json.GetProperty("title").GetString().ShouldBe(title);
        json.GetProperty("language").GetString().ShouldBe(lang);
        json.GetProperty("ingredients").GetArrayLength().ShouldBe(4);
    }

    [Fact]
    public async Task Recipe_WithoutServings_ReturnsTheRecipesOwnAmounts_Unscaled()
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en");

        var json = await ReadJsonAsync(response);
        json.GetProperty("baseServings").GetInt32().ShouldBe(4);
        json.GetProperty("servings").GetInt32().ShouldBe(4);
        json.GetProperty("ingredients").EnumerateArray().ShouldAllBe(i => !i.GetProperty("isScaled").GetBoolean());
    }

    [Fact]
    public async Task Recipe_Servings_ScalesWithWholeEggsAndFiftyGramSteps_AndLeavesToTasteAlone()
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en&servings=6");

        var json = await ReadJsonAsync(response);
        json.GetProperty("servings").GetInt32().ShouldBe(6);
        var ingredients = json.GetProperty("ingredients").EnumerateArray().ToDictionary(i => i.GetProperty("productId").GetGuid());

        var tomato = ingredients[GuestCatalogue.Tomato];
        tomato.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(600m);
        tomato.GetProperty("quantity").GetProperty("unit").GetString().ShouldBe("gram");
        tomato.GetProperty("isScaled").GetBoolean().ShouldBeTrue();

        var egg = ingredients[GuestCatalogue.Egg];
        egg.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(3m);
        egg.GetProperty("quantity").GetProperty("unit").GetString().ShouldBe("piece");

        var salt = ingredients[GuestCatalogue.Salt];
        salt.GetProperty("quantity").GetProperty("unit").GetString().ShouldBe("toTaste");
        salt.GetProperty("quantity").GetProperty("amount").ValueKind.ShouldBe(JsonValueKind.Null);
        salt.GetProperty("isScaled").GetBoolean().ShouldBeFalse();
        salt.GetProperty("isPantryStaple").GetBoolean().ShouldBeTrue();

        var basil = ingredients[GuestCatalogue.Basil];
        basil.GetProperty("isOptional").GetBoolean().ShouldBeTrue();
        basil.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(3m);
        basil.GetProperty("quantity").GetProperty("amountMax").GetDecimal().ShouldBe(4.5m);
    }

    [Fact]
    public async Task Recipe_Servings_RoundEggsToWholeNumbers()
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?servings=5");

        var egg = (await ReadJsonAsync(response)).GetProperty("ingredients").EnumerateArray()
            .Single(i => i.GetProperty("productId").GetGuid() == GuestCatalogue.Egg);
        // 2 eggs x 5/4 = 2.5 -> 3, never 2.5
        egg.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(3m);
    }

    [Fact]
    public async Task Recipe_AUserRecipeWithoutAFinnishTranslation_FallsBackToItsSourceLanguage()
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.UserPastaSlug}?lang=fi");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Content-Language").ShouldBe("bg");
        var json = await ReadJsonAsync(response);
        json.GetProperty("language").GetString().ShouldBe("bg");
        json.GetProperty("title").GetString().ShouldBe("Паста от мрежата");
        json.GetProperty("languages").EnumerateArray().Select(e => e.GetString()).ShouldBe(["bg", "en"]);
    }

    [Fact]
    public async Task Recipe_AUserRecipeShowsItsMachineTranslation_InEnglish()
    {
        using var response = await GetAsync($"/api/v1/recipes/{GuestCatalogue.UserPastaSlug}?lang=en");

        response.Header("Content-Language").ShouldBe("en");
        (await ReadJsonAsync(response)).GetProperty("title").GetString().ShouldBe("Pasta from the web");
    }

    [Theory]
    [InlineData("no-such-recipe")]
    [InlineData(GuestCatalogue.DraftSlug)]
    [InlineData(GuestCatalogue.PendingSlug)]
    public async Task Recipe_UnknownOrHidden_Is404ProblemDetails_WithLanguageHeaders(string slug)
    {
        using var response = await GetAsync($"/api/v1/recipes/{slug}?lang=en");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        response.Header("Content-Language").ShouldBe("en");
        response.Header("Vary").ShouldNotBeNull().ShouldContain("Accept-Language");
        var json = await ReadJsonAsync(response);
        json.GetProperty("type").GetString().ShouldBe(NotFoundType);
        json.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("Tomato-Soup", "servings=4", "slug")]
    [InlineData("bad_slug", "servings=4", "slug")]
    [InlineData("tomato--soup", "", "slug")]
    [InlineData(GuestCatalogue.SoupSlug, "servings=0", "servings")]
    [InlineData(GuestCatalogue.SoupSlug, "servings=51", "servings")]
    [InlineData(GuestCatalogue.SoupSlug, "servings=-2", "servings")]
    public async Task Recipe_InvalidInput_Is400WithCamelCaseKeys(string slug, string query, string key)
    {
        using var response = await GetAsync($"/api/v1/recipes/{slug}?{query}");

        await ShouldBeValidationProblemAsync(response, key);
    }

    [Fact]
    public async Task Recipe_SupportsConditionalRequests_WithETag()
    {
        using var client = factory.CreateClient();
        using var first = await client.GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en", Token);
        var etag = first.Headers.ETag.ShouldNotBeNull();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en");
        request.Headers.IfNoneMatch.Add(etag);
        using var second = await client.SendAsync(request, Token);

        second.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task Recipe_ETagDiffersByLanguageAndServings()
    {
        using var client = factory.CreateClient();
        using var en = await client.GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en", Token);
        using var fi = await client.GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=fi", Token);
        using var six = await client.GetAsync($"/api/v1/recipes/{GuestCatalogue.SoupSlug}?lang=en&servings=6", Token);

        new[] { en.Headers.ETag?.Tag, fi.Headers.ETag?.Tag, six.Headers.ETag?.Tag }.Distinct().Count().ShouldBe(3);
    }
}
