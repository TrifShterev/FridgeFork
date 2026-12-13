using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// <c>POST /api/v1/suggestions</c> with the cooking-time bounds (<c>minMinutes</c>/<c>maxMinutes</c>), through the real
/// pipeline on the in-memory guest catalogue (no database): tomato soup takes 30 minutes, the web pasta 40.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class CookingTimeSuggestionsTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Guid[] ThreeProducts = [GuestCatalogue.Tomato, GuestCatalogue.Basil, GuestCatalogue.Garlic];

    private static string Body(Guid[] products, int? min = null, int? max = null)
    {
        var body = new Dictionary<string, object?> { ["items"] = products.Select(id => new { productId = id }) };
        if (min is not null)
        {
            body["minMinutes"] = min;
        }

        if (max is not null)
        {
            body["maxMinutes"] = max;
        }

        return JsonSerializer.Serialize(body);
    }

    private async Task<HttpResponseMessage> PostAsync(string json)
    {
        using var client = factory.CreateClient();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync("/api/v1/suggestions?lang=en", content, Token);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    private static string[] Slugs(JsonElement json) =>
        [.. json.GetProperty("recipes").EnumerateArray().Select(r => r.GetProperty("slug").GetString()!).Order()];

    // ---------------------------------------------------------------- in range

    [Fact]
    public async Task NoBounds_ReturnsEveryMatchingRecipe_AsBefore()
    {
        using var response = await PostAsync(Body(ThreeProducts));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Slugs(await JsonOf(response)).ShouldBe([GuestCatalogue.SoupSlug, GuestCatalogue.UserPastaSlug]);
    }

    [Theory]
    [InlineData(null, 30, new[] { GuestCatalogue.SoupSlug })]
    [InlineData(null, 29, new string[0])]
    [InlineData(null, 40, new[] { GuestCatalogue.SoupSlug, GuestCatalogue.UserPastaSlug })]
    [InlineData(31, null, new[] { GuestCatalogue.UserPastaSlug })]
    [InlineData(30, null, new[] { GuestCatalogue.SoupSlug, GuestCatalogue.UserPastaSlug })]
    [InlineData(41, null, new string[0])]
    [InlineData(30, 30, new[] { GuestCatalogue.SoupSlug })]
    [InlineData(35, 45, new[] { GuestCatalogue.UserPastaSlug })]
    [InlineData(1, 1440, new[] { GuestCatalogue.SoupSlug, GuestCatalogue.UserPastaSlug })]
    public async Task Bounds_ReturnOnlyInRangeRecipes_Inclusively(int? min, int? max, string[] expected)
    {
        using var response = await PostAsync(Body(ThreeProducts, min, max));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonOf(response);
        Slugs(json).ShouldBe(expected);
        json.GetProperty("recipes").EnumerateArray().ShouldAllBe(r => (min == null || r.GetProperty("minutes").GetInt32() >= min) && (max == null || r.GetProperty("minutes").GetInt32() <= max));
    }

    [Fact]
    public async Task ARangeThatExcludesEverything_KeepsTheGate_AndEmptyLists()
    {
        using var response = await PostAsync(Body(ThreeProducts, max: 5));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonOf(response);
        json.GetProperty("gate").GetString().ShouldBe("recipes");
        json.GetProperty("productCount").GetInt32().ShouldBe(3);
        json.GetProperty("recipes").GetArrayLength().ShouldBe(0);
        json.GetProperty("menus").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task FewerThanThreeProducts_IsStillAHint_WithABound()
    {
        using var response = await PostAsync(Body([GuestCatalogue.Tomato, GuestCatalogue.Basil], max: 30));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonOf(response);
        json.GetProperty("gate").GetString().ShouldBe("hint");
        json.GetProperty("recipes").GetArrayLength().ShouldBe(0);
    }

    // ---------------------------------------------------------------- invalid

    [Theory]
    [InlineData(null, 0, "maxMinutes")]
    [InlineData(null, -5, "maxMinutes")]
    [InlineData(null, 1441, "maxMinutes")]
    [InlineData(0, null, "minMinutes")]
    [InlineData(-1, null, "minMinutes")]
    [InlineData(1441, null, "minMinutes")]
    [InlineData(30, 15, "maxMinutes")]
    public async Task BadBounds_Are400_WithCamelCaseKeys(int? min, int? max, string key)
    {
        using var response = await PostAsync(Body(ThreeProducts, min, max));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var json = await JsonOf(response);
        json.GetProperty("type").GetString().ShouldBe("https://fridgefork.app/problems/validation");
        json.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe([key]);
        json.GetProperty("errors").GetProperty(key)[0].GetString().ShouldNotBeNullOrWhiteSpace();
        json.EnumerateObject().Select(p => p.Name).ShouldNotContain("stackTrace");
    }

    [Fact]
    public async Task ANonNumericBound_Is400_NotAServerError()
    {
        using var response = await PostAsync("""{"items":[],"maxMinutes":"abc"}""");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }
}
