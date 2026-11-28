using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>Problem Details <c>type</c> is rebased onto <c>App:PublicWebBaseUrl</c> when set, and keeps the default when not.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class ProblemTypeRebaseTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> TypeOfAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Token);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.GetProperty("type").GetString()!;
    }

    [Theory]
    [InlineData("/api/v1/recipes/does-not-exist", "not-found")]
    [InlineData("/api/v1/recipes/sitemap-feed?pageSize=0", "validation")]
    [InlineData("/api/v1/does-not-exist", "not-found")]
    public async Task WithoutPublicWebBaseUrl_KeepsTheDefaultBase(string url, string slug)
    {
        using var client = factory.CreateClient();

        (await TypeOfAsync(client, url)).ShouldBe("https://fridgefork.app/problems/" + slug);
    }

    [Theory]
    [InlineData("https://example.test", "https://example.test/problems/")]
    [InlineData("https://example.test/", "https://example.test/problems/")]
    public async Task WithPublicWebBaseUrl_TypeIsRebased(string configured, string expectedBase)
    {
        using var rebased = factory.WithWebHostBuilder(b => b.UseSetting("App:PublicWebBaseUrl", configured));
        using var client = rebased.CreateClient();

        (await TypeOfAsync(client, "/api/v1/recipes/does-not-exist")).ShouldBe(expectedBase + "not-found");
        (await TypeOfAsync(client, "/api/v1/recipes/sitemap-feed?pageSize=0")).ShouldBe(expectedBase + "validation");
        (await TypeOfAsync(client, "/api/v1/does-not-exist")).ShouldBe(expectedBase + "not-found");
        using var response = await client.GetAsync("/api/v1/me", Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ProblemAssertions.SlugOf(await TypeOfBodyAsync(response)).ShouldBe("unauthorized");
    }

    private static async Task<string> TypeOfBodyAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.GetProperty("type").GetString()!;
    }
}
