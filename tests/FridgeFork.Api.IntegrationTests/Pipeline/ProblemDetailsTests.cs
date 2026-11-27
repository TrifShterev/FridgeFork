using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// Errors are RFC 7807 Problem Details with a traceId and no stack trace (AGENTS.md, API conventions).
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class ProblemDetailsTests(TestingApiFactory factory) : IClassFixture<TestingApiFactory>
{
    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    [InlineData("application/problem+json")]
    public async Task UnknownApiV1Route_Returns404ProblemDetails_WithTraceId(string? accept)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/does-not-exist");
        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = body.RootElement;
        root.GetProperty("status").GetInt32().ShouldBe(404);
        root.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        root.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UnknownApiV1Route_ProblemDetails_LeaksNoExceptionDetails()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist", TestContext.Current.CancellationToken);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var body = JsonDocument.Parse(json);
        var properties = body.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        properties.ShouldNotContain("exception");
        properties.ShouldNotContain("stackTrace");
        json.ShouldNotContain(" at ", Case.Sensitive);
    }
}
