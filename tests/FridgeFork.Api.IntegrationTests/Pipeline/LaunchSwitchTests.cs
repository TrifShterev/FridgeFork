using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The launch switch (<c>Launch:Public</c>): guest endpoints answer 403 <c>prelaunch</c> while it is false;
/// site-status and health are always open. The Testing environment defaults to launched. No database.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class LaunchSwitchTests(
    GuestTestingApiFactory testing,
    PrelaunchTestingApiFactory prelaunch,
    LaunchedTestingApiFactory launched,
    ProductionDefaultApiFactory production,
    ProductionLaunchedApiFactory productionLaunched)
    : IClassFixture<GuestTestingApiFactory>,
        IClassFixture<PrelaunchTestingApiFactory>,
        IClassFixture<LaunchedTestingApiFactory>,
        IClassFixture<ProductionDefaultApiFactory>,
        IClassFixture<ProductionLaunchedApiFactory>
{
    private const string PrelaunchType = "https://fridgefork.app/problems/prelaunch";

    private static readonly string SuggestionsBody = JsonSerializer.Serialize(new
    {
        items = new[] { GuestCatalogue.Tomato, GuestCatalogue.Basil, GuestCatalogue.Garlic }.Select(id => new { productId = id }),
    });

    /// <summary>Sends the three guest calls and returns their status codes.</summary>
    private static async Task<(HttpStatusCode Products, HttpStatusCode Suggestions, HttpStatusCode Recipe)> GuestCallsAsync(HttpClient client)
    {
        var token = TestContext.Current.CancellationToken;
        using var products = await client.GetAsync("/api/v1/products?search=tom", token);
        using var content = new StringContent(SuggestionsBody, Encoding.UTF8, "application/json");
        using var suggestions = await client.PostAsync("/api/v1/suggestions", content, token);
        using var recipe = await client.GetAsync("/api/v1/recipes/" + GuestCatalogue.SoupSlug, token);
        return (products.StatusCode, suggestions.StatusCode, recipe.StatusCode);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.Clone();
    }

    // ---- launched

    [Fact]
    public async Task Testing_DefaultsToLaunched_GuestEndpointsAreOpen()
    {
        using var client = testing.CreateClient();

        var (products, suggestions, recipe) = await GuestCallsAsync(client);

        products.ShouldBe(HttpStatusCode.OK);
        suggestions.ShouldBe(HttpStatusCode.OK);
        recipe.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Testing_DefaultsToLaunched_SiteStatusSaysPublic()
    {
        using var client = testing.CreateClient();

        using var response = await client.GetAsync("/api/v1/site-status", TestContext.Current.CancellationToken);

        var json = await ReadJsonAsync(response);
        json.GetProperty("isPublic").GetBoolean().ShouldBeTrue();
        json.GetProperty("catalogueReady").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task LaunchPublicTrue_OpensTheGuestEndpoints()
    {
        using var client = launched.CreateClient();

        var (products, suggestions, recipe) = await GuestCallsAsync(client);

        (products, suggestions, recipe).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK));
    }

    [Fact]
    public async Task Production_LaunchPublicTrue_OpensTheGuestEndpoints()
    {
        using var client = productionLaunched.CreateClient();

        var (products, suggestions, recipe) = await GuestCallsAsync(client);
        using var status = await client.GetAsync("/api/v1/site-status", TestContext.Current.CancellationToken);

        (products, suggestions, recipe).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK));
        (await ReadJsonAsync(status)).GetProperty("isPublic").GetBoolean().ShouldBeTrue();
    }

    // ---- not launched

    [Fact]
    public async Task LaunchPublicFalse_OverridesTheTestingDefault()
    {
        using var client = prelaunch.CreateClient();

        using var status = await client.GetAsync("/api/v1/site-status", TestContext.Current.CancellationToken);
        var (products, suggestions, recipe) = await GuestCallsAsync(client);

        (await ReadJsonAsync(status)).GetProperty("isPublic").GetBoolean().ShouldBeFalse();
        (products, suggestions, recipe).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Production_WithoutLaunchPublic_IsNotLaunched()
    {
        using var client = production.CreateClient();

        using var status = await client.GetAsync("/api/v1/site-status", TestContext.Current.CancellationToken);
        var (products, suggestions, recipe) = await GuestCallsAsync(client);

        (await ReadJsonAsync(status)).GetProperty("isPublic").GetBoolean().ShouldBeFalse();
        (products, suggestions, recipe).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    [Theory]
    [InlineData("en", "FridgeFork is coming soon.")]
    [InlineData("bg", "FridgeFork стартира скоро.")]
    [InlineData("fi", "FridgeFork avautuu pian.")]
    public async Task Prelaunch_403_IsProblemDetailsWithThePrelaunchType_InTheRequestLanguage(string lang, string title)
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync("/api/v1/products?search=tom&lang=" + lang, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        response.Header("Content-Language").ShouldBe(lang);
        response.Header("Vary").ShouldNotBeNull().ShouldContain("Accept-Language");
        var json = await ReadJsonAsync(response);
        json.GetProperty("status").GetInt32().ShouldBe(403);
        json.GetProperty("type").GetString().ShouldBe(PrelaunchType);
        json.GetProperty("title").GetString().ShouldBe(title);
        json.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Prelaunch_ComesBeforeValidation_AnInvalidRequestIsStill403()
    {
        using var client = prelaunch.CreateClient();
        var token = TestContext.Current.CancellationToken;

        using var products = await client.GetAsync("/api/v1/products?limit=0", token);
        using var recipe = await client.GetAsync("/api/v1/recipes/Not_A_Slug?servings=999", token);
        using var empty = new StringContent("""{"items":[{"productId":"00000000-0000-0000-0000-000000000000"}]}""", Encoding.UTF8, "application/json");
        using var suggestions = await client.PostAsync("/api/v1/suggestions", empty, token);

        products.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        recipe.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        suggestions.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Prelaunch_UnknownRecipeIsStill403_NotA404_SoNothingLeaksAboutTheCatalogue()
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/no-such-recipe", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Prelaunch_SiteStatusIsOpen_AndNotCached()
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync("/api/v1/site-status", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        var json = await ReadJsonAsync(response);
        json.GetProperty("isPublic").GetBoolean().ShouldBeFalse();
        json.GetProperty("catalogueReady").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    public async Task Prelaunch_HealthEndpointsAreOpen(string path)
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Prelaunch_UnknownRoutesStayA404()
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Prelaunch_SecurityHeadersAreStillOnTheForbiddenResponse()
    {
        using var client = prelaunch.CreateClient();

        using var response = await client.GetAsync("/api/v1/products", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        response.Header("X-Content-Type-Options").ShouldBe("nosniff");
    }
}
