using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

[Trait("DbGroup", "NonDb")]
public sealed class DietSuggestionsTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Body(string[] diets) => JsonSerializer.Serialize(new
    {
        items = new[]
        {
            new { productId = GuestCatalogue.Tomato },
            new { productId = GuestCatalogue.Basil },
            new { productId = GuestCatalogue.Garlic },
            new { productId = GuestCatalogue.Cheese },
            new { productId = GuestCatalogue.Egg },
            new { productId = GuestCatalogue.Salt },
        },
        diets,
    });

    private async Task<HttpResponseMessage> PostAsync(string json)
    {
        using var client = factory.CreateClient();
        return await client.PostAsync(
            "/api/v1/suggestions?lang=en",
            new StringContent(json, Encoding.UTF8, "application/json"),
            Token);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task KnownDietFilter_ReturnsOkAndPreservesRecipesGate()
    {
        using var response = await PostAsync(Body(["vegetarian"]));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonOf(response);
        json.GetProperty("gate").GetString().ShouldBe("recipesAndMenus");
        json.GetProperty("recipes").GetArrayLength().ShouldBe(0);
        json.GetProperty("menus").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData("[\"VEGAN\"]")]
    [InlineData("[\"vegan\",\"vegan\"]")]
    [InlineData("[\"unknown\"]")]
    public async Task InvalidDietFilter_ReturnsProblemDetails(string diets)
    {
        using var response = await PostAsync($$"""{"items":[],"diets":{{diets}}}""");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var json = await JsonOf(response);
        json.GetProperty("type").GetString().ShouldBe("https://fridgefork.app/problems/validation");
        json.GetProperty("errors").EnumerateObject().ShouldNotBeEmpty();
        json.EnumerateObject().Select(p => p.Name).ShouldNotContain("stackTrace");
    }

    [Fact]
    public async Task EmptyDietFilter_IsEquivalentToNoDietFilter()
    {
        using var response = await PostAsync(Body([]));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonOf(response);
        json.GetProperty("gate").GetString().ShouldBe("recipesAndMenus");
        json.GetProperty("recipes").GetArrayLength().ShouldBe(2);
    }
}
