using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The OpenAPI document is served in Development and Testing only; the Scalar UI in Development only.
/// Production exposes neither.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class ProductionOpenApiExposureTests(ProductionApiFactory factory) : IClassFixture<ProductionApiFactory>
{
    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/scalar")]
    [InlineData("/scalar/v1")]
    public async Task ApiDocs_AreNotServed(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Health_IsServed()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}

[Trait("DbGroup", "NonDb")]
public sealed class TestingOpenApiExposureTests(TestingApiFactory factory) : IClassFixture<TestingApiFactory>
{
    [Fact]
    public async Task OpenApiDocument_IsServed_AsFridgeForkV1()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        root.GetProperty("openapi").GetString().ShouldNotBeNull().ShouldStartWith("3.");
        root.GetProperty("info").GetProperty("title").GetString().ShouldBe("FridgeFork API");
        root.GetProperty("info").GetProperty("version").GetString().ShouldBe("v1");
    }

    [Fact]
    public async Task ScalarUi_IsNotServed()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/scalar", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}

[Trait("DbGroup", "NonDb")]
public sealed class DevelopmentOpenApiExposureTests(DevelopmentApiFactory factory) : IClassFixture<DevelopmentApiFactory>
{
    [Fact]
    public async Task OpenApiDocument_IsServed()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ScalarUi_IsServed_WithoutTheJsonOnlyCsp()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/scalar/v1", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("text/html");
        // The UI needs scripts and styles, so the API's `default-src 'none'` CSP must not apply here.
        (response.Header("Content-Security-Policy") ?? string.Empty).ShouldNotContain("default-src 'none'");
    }
}
