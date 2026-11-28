using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// CORS allows only the configured web origin (Development: the Vite dev server), with credentials for the
/// refresh cookie. Any other origin gets no CORS headers at all.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class CorsTests(DevelopmentApiFactory factory) : IClassFixture<DevelopmentApiFactory>
{
    private const string AllowedOrigin = "http://localhost:5173";
    private const string OtherOrigin = "https://evil.example";

    private static HttpRequestMessage SimpleGet(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", origin);
        return request;
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/suggestions");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type,authorization");
        return request;
    }

    [Fact]
    public async Task ConfiguredOrigin_GetsAllowOriginAndCredentials()
    {
        using var client = factory.CreateClient();
        using var request = SimpleGet(AllowedOrigin);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Header("Access-Control-Allow-Origin").ShouldBe(AllowedOrigin);
        response.Header("Access-Control-Allow-Credentials").ShouldBe("true");
    }

    [Fact]
    public async Task OtherOrigin_GetsNoCorsHeaders()
    {
        using var client = factory.CreateClient();
        using var request = SimpleGet(OtherOrigin);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Header("Access-Control-Allow-Origin").ShouldBeNull();
        response.Header("Access-Control-Allow-Credentials").ShouldBeNull();
    }

    [Fact]
    public async Task ConfiguredOrigin_Preflight_IsAllowedWithCredentials()
    {
        using var client = factory.CreateClient();
        using var request = Preflight(AllowedOrigin);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        ((int)response.StatusCode).ShouldBeInRange(200, 299);
        response.Header("Access-Control-Allow-Origin").ShouldBe(AllowedOrigin);
        response.Header("Access-Control-Allow-Credentials").ShouldBe("true");
        response.Header("Access-Control-Allow-Methods").ShouldNotBeNull().ShouldContain("POST");
    }

    [Fact]
    public async Task OtherOrigin_Preflight_GetsNoCorsHeaders()
    {
        using var client = factory.CreateClient();
        using var request = Preflight(OtherOrigin);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Header("Access-Control-Allow-Origin").ShouldBeNull();
        response.Header("Access-Control-Allow-Credentials").ShouldBeNull();
        response.Header("Access-Control-Allow-Methods").ShouldBeNull();
    }
}
