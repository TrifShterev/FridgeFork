using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The SEO feeds (sitemap feed, browse hubs, facets) and the recipe page's <c>related</c> / <c>isIndexable</c>, on the
/// in-memory <see cref="SeoCatalogue"/> (no database): exclusions, ordering, paging, validators and headers.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class SeoFeedEndpointTests(SeoTestingApiFactory factory) : IClassFixture<SeoTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Regex SlugFormat = new(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.CultureInvariant);

    private async Task<(HttpResponseMessage Response, JsonElement Json)> GetJsonAsync(string url)
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync(url, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        using var document = JsonDocument.Parse(text);
        return (response, document.RootElement.Clone());
    }

    private static string[] Slugs(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()!)];

    // ---- sitemap feed

    [Fact]
    public async Task SitemapFeed_ExcludesGotvachPrivateAndUnlisted_OrderedBySlug()
    {
        var (response, json) = await GetJsonAsync("/api/v1/recipes/sitemap-feed");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var slugs = Slugs(json);
        slugs.ShouldBe(["english-only-pie", "greek-main", "italian-dessert", "italian-main", "tomato-soup", "web-pasta"]);
        slugs.ShouldNotContain(SeoCatalogue.GotvachSlug);
        slugs.ShouldNotContain(SeoCatalogue.PrivateSlug);
        slugs.ShouldNotContain(GuestCatalogue.DraftSlug);
        slugs.ShouldNotContain(GuestCatalogue.PendingSlug);
        json.GetProperty("totalCount").GetInt32().ShouldBe(6);
        slugs.ShouldAllBe(s => SlugFormat.IsMatch(s));
    }

    [Fact]
    public async Task SitemapFeed_ListsTheLanguagesAndLastModified()
    {
        var (_, json) = await GetJsonAsync("/api/v1/recipes/sitemap-feed");

        var items = json.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("slug").GetString()!);
        items["english-only-pie"].GetProperty("languages").EnumerateArray().Select(l => l.GetString()).ShouldBe(["en"]);
        items["greek-main"].GetProperty("languages").EnumerateArray().Select(l => l.GetString()).ShouldBe(["bg", "en", "fi"]);
        items["greek-main"].GetProperty("updatedAt").GetDateTimeOffset().ShouldBe(new DateTimeOffset(2026, 3, 5, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task SitemapFeed_Pages()
    {
        var (_, first) = await GetJsonAsync("/api/v1/recipes/sitemap-feed?page=1&pageSize=4");
        var (_, second) = await GetJsonAsync("/api/v1/recipes/sitemap-feed?page=2&pageSize=4");
        var (_, third) = await GetJsonAsync("/api/v1/recipes/sitemap-feed?page=3&pageSize=4");

        Slugs(first).ShouldBe(["english-only-pie", "greek-main", "italian-dessert", "italian-main"]);
        Slugs(second).ShouldBe(["tomato-soup", "web-pasta"]);
        Slugs(third).ShouldBeEmpty();
        second.GetProperty("totalCount").GetInt32().ShouldBe(6);
    }

    [Theory]
    [InlineData("/api/v1/recipes/sitemap-feed?pageSize=5001")]
    [InlineData("/api/v1/recipes/sitemap-feed?pageSize=0")]
    [InlineData("/api/v1/recipes/sitemap-feed?page=0")]
    [InlineData("/api/v1/recipes/browse?pageSize=101")]
    [InlineData("/api/v1/recipes/browse?course=soup")]
    [InlineData("/api/v1/recipes/browse?course=99")]
    [InlineData("/api/v1/recipes/browse?cuisine=Ital!an")]
    [InlineData("/api/v1/recipes/facets?minCount=0")]
    [InlineData("/api/v1/recipes/facets?minCount=1001")]
    public async Task Feeds_InvalidInput_Is400ValidationProblem(string url)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url, Token);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
    }

    // ---- browse

    [Fact]
    public async Task Browse_FiltersByCuisineAndCourseTogether()
    {
        var (_, both) = await GetJsonAsync("/api/v1/recipes/browse?lang=en&cuisine=italian&course=main");
        var (_, cuisine) = await GetJsonAsync("/api/v1/recipes/browse?lang=en&cuisine=italian");

        Slugs(both).Order().ShouldBe(["italian-main", "tomato-soup", "web-pasta"]);
        both.GetProperty("totalCount").GetInt32().ShouldBe(3);
        cuisine.GetProperty("totalCount").GetInt32().ShouldBe(4);
        Slugs(cuisine).ShouldNotContain(SeoCatalogue.GotvachSlug);
    }

    [Fact]
    public async Task Browse_OnlyRecipesShownInTheRequestLanguage()
    {
        var (_, en) = await GetJsonAsync("/api/v1/recipes/browse?lang=en");
        var (_, fi) = await GetJsonAsync("/api/v1/recipes/browse?lang=fi");

        Slugs(en).ShouldContain("english-only-pie");
        Slugs(fi).ShouldNotContain("english-only-pie");
        Slugs(fi).ShouldNotContain("web-pasta");
        en.GetProperty("totalCount").GetInt32().ShouldBe(6);
        fi.GetProperty("totalCount").GetInt32().ShouldBe(4);
        Slugs(en).ShouldAllBe(s => SlugFormat.IsMatch(s));
    }

    [Fact]
    public async Task Browse_UnknownCuisine_HasTotalCountZero()
    {
        var (response, json) = await GetJsonAsync("/api/v1/recipes/browse?cuisine=atlantis");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        json.GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    // ---- facets

    [Fact]
    public async Task Facets_CountIndexableRecipesInTheRequestLanguage_AndHonourMinCount()
    {
        var (_, all) = await GetJsonAsync("/api/v1/recipes/facets?lang=en");
        var (_, min3) = await GetJsonAsync("/api/v1/recipes/facets?lang=en&minCount=3");

        all.GetProperty("totalCount").GetInt32().ShouldBe(6);
        all.GetProperty("cuisines").EnumerateArray().Select(c => (c.GetProperty("cuisine").GetString(), c.GetProperty("count").GetInt32()))
            .ShouldBe([("italian", 4), ("greek", 2)]);
        min3.GetProperty("cuisines").EnumerateArray().Select(c => c.GetProperty("cuisine").GetString()).ShouldBe(["italian"]);
    }

    // ---- related and isIndexable on the recipe page

    [Fact]
    public async Task Recipe_Related_NeverSelf_ExcludesHiddenAndRanksSameCuisineFirst()
    {
        var (response, json) = await GetJsonAsync("/api/v1/recipes/tomato-soup?lang=en");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        json.GetProperty("isIndexable").GetBoolean().ShouldBeTrue();
        var related = Slugs(new JsonElementWrapper(json.GetProperty("related")).AsItems());
        related.ShouldNotContain("tomato-soup");
        related.ShouldNotContain(SeoCatalogue.GotvachSlug);
        related.ShouldNotContain(SeoCatalogue.PrivateSlug);
        related.Take(2).Order().ShouldBe(["italian-main", "web-pasta"]);
        related.Skip(2).ShouldBe(["italian-dessert", "greek-main"]);
        related.ShouldAllBe(s => SlugFormat.IsMatch(s));
    }

    [Fact]
    public async Task Recipe_FromWeb_IsIndexable()
    {
        var (_, json) = await GetJsonAsync("/api/v1/recipes/web-pasta?lang=en");

        json.GetProperty("isIndexable").GetBoolean().ShouldBeTrue();
    }

    // ---- headers

    [Theory]
    [InlineData("/api/v1/recipes/sitemap-feed")]
    [InlineData("/api/v1/recipes/browse")]
    [InlineData("/api/v1/recipes/facets")]
    public async Task Feeds_AreCachedForAnHour(string url)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldBe("public, max-age=3600");
    }

    [Theory]
    [InlineData("/api/v1/recipes/sitemap-feed", HttpStatusCode.OK)]
    [InlineData("/api/v1/recipes/tomato-soup", HttpStatusCode.OK)]
    [InlineData("/api/v1/recipes/does-not-exist", HttpStatusCode.NotFound)]
    [InlineData("/api/v1/recipes/sitemap-feed?pageSize=0", HttpStatusCode.BadRequest)]
    [InlineData("/health", HttpStatusCode.OK)]
    public async Task EveryResponse_CarriesXRobotsTagNoindex(string url, HttpStatusCode status)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url, Token);

        response.StatusCode.ShouldBe(status);
        response.Header("X-Robots-Tag").ShouldBe("noindex");
    }

    /// <summary>Tiny helper so a <c>related</c> array reads like a list response with <c>items</c>.</summary>
    private readonly record struct JsonElementWrapper(JsonElement Array)
    {
        public JsonElement AsItems()
        {
            using var document = JsonDocument.Parse("{\"items\":" + Array.GetRawText() + "}");
            return document.RootElement.Clone();
        }
    }
}
