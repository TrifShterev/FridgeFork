using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary><c>GET /api/v1/recipes/{slug}</c>: <c>diets</c> is always a JSON array, filled from the loaded index.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class RecipeDietsTests(GuestTestingApiFactory plain, DietedTestingApiFactory dieted)
    : IClassFixture<GuestTestingApiFactory>, IClassFixture<DietedTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> RecipeAsync(GuestApiFactory factory, string slug, string query = "lang=en")
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync($"/api/v1/recipes/{slug}?{query}", Token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Diets_AreAnEmptyArray_NeverNull_WhenNoProductIsClassified()
    {
        var json = await RecipeAsync(plain, GuestCatalogue.SoupSlug);

        json.TryGetProperty("diets", out var diets).ShouldBeTrue("the property must be present");
        diets.ValueKind.ShouldBe(JsonValueKind.Array);
        diets.GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Diets_ListTheDietsTheRecipeFits_InDietCodesAllOrder()
    {
        var json = await RecipeAsync(dieted, GuestCatalogue.SoupSlug);

        json.GetProperty("diets").EnumerateArray().Select(d => d.GetString()).ShouldBe(GuestCatalogue.SoupDiets);
    }

    [Theory]
    [InlineData("lang=bg")]
    [InlineData("lang=fi")]
    [InlineData("lang=en&servings=6")]
    public async Task Diets_DoNotDependOnLanguageOrServings(string query)
    {
        var json = await RecipeAsync(dieted, GuestCatalogue.SoupSlug, query);

        json.GetProperty("diets").EnumerateArray().Select(d => d.GetString()).ShouldBe(GuestCatalogue.SoupDiets);
    }

    [Fact]
    public async Task Diets_OfAUserRecipeWithUnclassifiedProducts_AreAnEmptyArray()
    {
        var json = await RecipeAsync(plain, GuestCatalogue.UserPastaSlug);

        json.GetProperty("diets").ValueKind.ShouldBe(JsonValueKind.Array);
        json.GetProperty("diets").GetArrayLength().ShouldBe(0);
    }
}
