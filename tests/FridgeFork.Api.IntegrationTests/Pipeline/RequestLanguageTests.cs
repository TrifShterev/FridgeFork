using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// Response language: <c>?lang=</c>, then <c>Accept-Language</c> (q-values, region subtags), then Bulgarian. Echoed in
/// <c>Content-Language</c>; <c>Vary: Accept-Language</c> on every response. No database.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class RequestLanguageTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    private const string SiteStatus = "/api/v1/site-status";

    private async Task<HttpResponseMessage> GetAsync(string url, string? acceptLanguage = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage).ShouldBeTrue();
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("", null, "bg")]                                    // nothing asked: Bulgarian
    [InlineData("?lang=bg", null, "bg")]
    [InlineData("?lang=en", null, "en")]
    [InlineData("?lang=fi", null, "fi")]
    [InlineData("?lang=EN", null, "en")]                            // case-insensitive
    [InlineData("?lang=en-GB", null, "en")]                         // region ignored
    [InlineData("?lang=de", null, "bg")]                            // unsupported: ignored, not rejected
    [InlineData("?lang=", null, "bg")]
    [InlineData("?lang=english", null, "bg")]
    [InlineData("?lang=en", "fi", "en")]                            // ?lang beats Accept-Language
    [InlineData("?lang=bg", "en", "bg")]
    [InlineData("?lang=de", "fi", "fi")]                            // unsupported ?lang falls through to the header
    [InlineData("", "en", "en")]
    [InlineData("", "fi", "fi")]
    [InlineData("", "en-GB", "en")]                                 // region ignored
    [InlineData("", "en-US,en;q=0.9", "en")]
    [InlineData("", "fi-FI,fi;q=0.9,en;q=0.8", "fi")]
    [InlineData("", "fi;q=0.5, en;q=0.9", "en")]                    // q-values honoured
    [InlineData("", "fi, en;q=0.9", "fi")]                          // no q means 1
    [InlineData("", "en;q=0.3, bg;q=0.7", "bg")]
    [InlineData("", "de, fi;q=0.4", "fi")]                          // unsupported entries are skipped
    [InlineData("", "de-DE,de;q=0.9", "bg")]                        // nothing supported: Bulgarian
    [InlineData("", "*", "bg")]
    [InlineData("", "en;q=0, fi;q=0.2", "fi")]                      // q=0 means "not acceptable"
    [InlineData("", "en;q=0", "bg")]
    public async Task Language_IsResolved_AndEchoedInContentLanguage(string query, string? acceptLanguage, string expected)
    {
        using var response = await GetAsync(SiteStatus + query, acceptLanguage);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Content-Language").ShouldBe(expected);
    }

    [Theory]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/api/v1/site-status", HttpStatusCode.OK)]
    [InlineData("/api/v1/does-not-exist", HttpStatusCode.NotFound)]
    [InlineData("/api/v1/recipes/no-such-recipe", HttpStatusCode.NotFound)]
    [InlineData("/api/v1/products?limit=0", HttpStatusCode.BadRequest)]
    public async Task EveryResponse_CarriesContentLanguageAndVaryAcceptLanguage(string url, HttpStatusCode status)
    {
        using var response = await GetAsync(url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "lang=fi");

        response.StatusCode.ShouldBe(status);
        response.Header("Content-Language").ShouldBe("fi");
        response.Header("Vary").ShouldNotBeNull().ShouldContain("Accept-Language");
    }

    [Fact]
    public async Task NotFound_UsesTheRequestedLanguage_ForContentLanguage()
    {
        using var response = await GetAsync("/api/v1/recipes/no-such-recipe", acceptLanguage: "en-GB");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Header("Content-Language").ShouldBe("en");
        response.Header("Vary").ShouldNotBeNull().ShouldContain("Accept-Language");
    }

    [Theory]
    [InlineData("bg", "Не е намерено.")]
    [InlineData("en", "Not found.")]
    [InlineData("fi", "Ei löytynyt.")]
    public async Task ProblemDetailsTitle_IsLocalized(string lang, string expectedTitle)
    {
        using var response = await GetAsync("/api/v1/does-not-exist?lang=" + lang);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.RootElement.GetProperty("title").GetString().ShouldBe(expectedTitle);
    }

    [Fact]
    public async Task ProblemDetailsTitle_FollowsAcceptLanguage_WhenThereIsNoQuery()
    {
        using var response = await GetAsync("/api/v1/does-not-exist", acceptLanguage: "fi-FI,fi;q=0.9");

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.RootElement.GetProperty("title").GetString().ShouldBe("Ei löytynyt.");
    }
}
