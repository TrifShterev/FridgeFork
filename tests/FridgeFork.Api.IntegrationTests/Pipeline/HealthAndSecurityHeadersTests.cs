using System.Net;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// GET /health and the baseline security headers every response carries (application-api, Wave 1.1).
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class HealthAndSecurityHeadersTests(TestingApiFactory factory) : IClassFixture<TestingApiFactory>
{
    [Fact]
    public async Task Health_Returns200()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("X-Content-Type-Options", "nosniff")]
    [InlineData("Referrer-Policy", "no-referrer")]
    [InlineData("X-Frame-Options", "DENY")]
    public async Task Health_CarriesFixedSecurityHeader(string header, string expected)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.Header(header).ShouldBe(expected);
    }

    [Fact]
    public async Task Health_CarriesRestrictivePermissionsPolicy()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        var policy = response.Header("Permissions-Policy");
        policy.ShouldNotBeNullOrWhiteSpace();
        policy.ShouldContain("camera=()");
        policy.ShouldContain("geolocation=()");
        policy.ShouldContain("microphone=()");
    }

    [Fact]
    public async Task Health_CarriesContentSecurityPolicy_DefaultSrcNone()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        var csp = response.Header("Content-Security-Policy");
        csp.ShouldNotBeNull();
        csp.Split(';', StringSplitOptions.TrimEntries).ShouldContain("default-src 'none'");
    }

    [Fact]
    public async Task Health_HasNoServerHeader()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.Headers.Server.ShouldBeEmpty();
    }

    [Fact]
    public async Task SecurityHeaders_AreAlsoOnErrorResponses()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Header("X-Content-Type-Options").ShouldBe("nosniff");
        response.Header("Content-Security-Policy").ShouldNotBeNull().ShouldStartWith("default-src 'none'");
    }
}
