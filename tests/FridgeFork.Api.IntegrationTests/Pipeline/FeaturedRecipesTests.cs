using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// <c>GET /api/v1/recipes/featured</c> through the real pipeline on <see cref="FeaturedCatalogue"/> (in memory, no database):
/// the pool per language, the card shape, the <c>count</c> rules, the language rules, the headers and the routing.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class FeaturedRecipesTests(FeaturedTestingApiFactory factory) : IClassFixture<FeaturedTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> GetAsync(string query = "", string? acceptLanguage = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/recipes/featured" + query);
        if (acceptLanguage is not null)
        {
            request.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        }

        return await client.SendAsync(request, Token);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    private static JsonElement[] Items(JsonElement json) => [.. json.GetProperty("items").EnumerateArray()];

    private static string[] Slugs(JsonElement json) => [.. Items(json).Select(i => i.GetProperty("slug").GetString()!)];

    private static async Task ShouldBeValidationOnAsync(HttpResponseMessage response, string key)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var json = await ReadJsonAsync(response);
        json.GetProperty("type").GetString().ShouldBe("https://fridgefork.app/problems/validation");
        json.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe([key]);
    }

    // ---- the pool

    [Fact]
    public async Task Pool_English_OnlyTheRecipeWithAReviewedEnglishTitleAndAPhoto()
    {
        using var response = await GetAsync("?lang=en&count=12");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Slugs(await ReadJsonAsync(response)).ShouldBe([FeaturedCatalogue.SoupSlug]);
    }

    [Theory]
    [InlineData("fi")]
    [InlineData("bg")]
    public async Task Pool_FinnishAndBulgarian_ShowTheUserRecipesWithAMachineOrSourceTitle(string lang)
    {
        using var response = await GetAsync($"?lang={lang}&count=12");

        var slugs = Slugs(await ReadJsonAsync(response));
        slugs.Length.ShouldBe(3);
        slugs.ShouldBe(FeaturedCatalogue.FeaturableSlugs, ignoreOrder: true);
    }

    [Fact]
    public async Task Pool_NeverContainsAPhotolessMalformedPrivatePendingDraftOrOptionalOnlyRecipe()
    {
        using var response = await GetAsync("?lang=fi&count=12");

        var slugs = Slugs(await ReadJsonAsync(response));
        slugs.ShouldNotContain(FeaturedCatalogue.NoPhotoSlug);
        slugs.ShouldNotContain(FeaturedCatalogue.MalformedPhotoSlug);
        slugs.ShouldNotContain(FeaturedCatalogue.PrivatePhotoSlug);
        slugs.ShouldNotContain(FeaturedCatalogue.PendingPhotoSlug);
        slugs.ShouldNotContain(FeaturedCatalogue.CatalogueDraftSlug);
        slugs.ShouldNotContain(FeaturedCatalogue.OptionalOnlySlug);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    [InlineData("bg")]
    public async Task EveryCard_HasAnImageUrl_TheRequestedLanguage_AndNoFridgeMatch(string lang)
    {
        using var response = await GetAsync($"?lang={lang}&count=12");

        var items = Items(await ReadJsonAsync(response));
        items.ShouldNotBeEmpty();
        foreach (var item in items)
        {
            item.GetProperty("language").GetString().ShouldBe(lang);
            item.GetProperty("imageUrl").GetString().ShouldNotBeNullOrWhiteSpace();
            item.GetProperty("imageUrl").GetString().ShouldStartWith("/api/v1/media/recipes/");
            item.GetProperty("coverage").GetDouble().ShouldBe(0);
            item.GetProperty("matchedCount").GetInt32().ShouldBe(0);
            item.GetProperty("missing").GetArrayLength().ShouldBe(0);
        }
    }

    // ---- count

    [Fact]
    public async Task Count_Omitted_IsThree()
    {
        using var response = await GetAsync("?lang=fi");

        Items(await ReadJsonAsync(response)).Length.ShouldBe(3);
    }

    [Fact]
    public async Task Count_One_ReturnsOne()
    {
        using var response = await GetAsync("?lang=fi&count=1");

        Items(await ReadJsonAsync(response)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task Count_Twelve_IsAcceptedAndCappedByThePool()
    {
        using var response = await GetAsync("?lang=fi&count=12");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Items(await ReadJsonAsync(response)).Length.ShouldBe(3);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("13")]
    [InlineData("-1")]
    public async Task Count_OutOfRange_Is400OnCount(string count)
    {
        using var response = await GetAsync("?count=" + count);

        await ShouldBeValidationOnAsync(response, "count");
    }

    [Fact]
    public async Task Count_NotAnInteger_Is400()
    {
        using var response = await GetAsync("?count=abc");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    // ---- language

    [Fact]
    public async Task LangParameter_BeatsAcceptLanguage()
    {
        using var response = await GetAsync("?lang=fi&count=1", acceptLanguage: "en");

        response.Header("Content-Language").ShouldBe("fi");
        var item = Items(await ReadJsonAsync(response)).ShouldHaveSingleItem();
        item.GetProperty("language").GetString().ShouldBe("fi");
    }

    [Fact]
    public async Task AcceptLanguage_IsUsedWithoutTheLangParameter()
    {
        using var response = await GetAsync("?count=12", acceptLanguage: "en");

        response.Header("Content-Language").ShouldBe("en");
        Slugs(await ReadJsonAsync(response)).ShouldBe([FeaturedCatalogue.SoupSlug]);
    }

    // ---- headers and routing

    [Fact]
    public async Task Response_IsNoStore()
    {
        using var response = await GetAsync("?lang=en");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }

    [Fact]
    public async Task FeaturedIsNotRoutedToTheRecipePageBySlug()
    {
        using var response = await GetAsync("?lang=en");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await ReadJsonAsync(response);
        json.TryGetProperty("items", out _).ShouldBeTrue();
        json.TryGetProperty("title", out _).ShouldBeFalse();
    }
}

/// <summary>Featured recipes when the catalogue has no listed recipe: 200 with an empty list.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class FeaturedRecipesEmptyPoolTests(FeaturedEmptyApiFactory factory) : IClassFixture<FeaturedEmptyApiFactory>
{
    [Fact]
    public async Task EmptyPool_Is200WithAnEmptyList()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/featured?lang=en&count=3", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("items").GetArrayLength().ShouldBe(0);
    }
}

/// <summary>Featured recipes before launch: guests get 403 <c>prelaunch</c>.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class FeaturedRecipesPrelaunchTests(FeaturedPrelaunchApiFactory factory) : IClassFixture<FeaturedPrelaunchApiFactory>
{
    [Fact]
    public async Task PrelaunchGuest_Gets403Prelaunch()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/featured?lang=en", TestContext.Current.CancellationToken);

        await response.ShouldBeProblemAsync(System.Net.HttpStatusCode.Forbidden, "prelaunch");
    }
}

/// <summary>Featured recipes while the catalogue index is not loaded: 503 <c>catalogue-not-ready</c>.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class FeaturedRecipesUnloadedTests(UnloadedCatalogueApiFactory factory) : IClassFixture<UnloadedCatalogueApiFactory>
{
    [Fact]
    public async Task BeforeTheCatalogueLoads_Is503CatalogueNotReady()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/featured?lang=en", TestContext.Current.CancellationToken);

        await response.ShouldBeProblemAsync(System.Net.HttpStatusCode.ServiceUnavailable, "catalogue-not-ready");
    }
}
