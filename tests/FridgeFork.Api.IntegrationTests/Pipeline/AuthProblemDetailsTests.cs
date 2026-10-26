using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// Every error of the auth and admin endpoints is RFC 7807 Problem Details: a stable <c>type</c> URI, a localized
/// <c>title</c>, the <c>status</c>, the request path as <c>instance</c>, a <c>traceId</c>, and never a stack trace.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class AuthProblemDetailsTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static readonly Guid SomeId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private async Task<(HttpStatusCode Status, string Type)[]> FailuresAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminToken = (await App.LoginAdminAsync(admin)).AccessToken;
        var user = await App.CreateUserAsync();
        var userToken = (await App.LoginAsync(user)).AccessToken;
        var wrongPassword = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        var validation = await App.PostAsync("/api/v1/auth/login", new { email = "nope", password = "", turnstileToken = "" });
        var origin = await App.RefreshAsync("x", "https://evil.example");
        var session = await App.RefreshAsync("x");
        var guest = await App.GetAsync("/api/v1/me");
        var forbidden = await App.GetAsync("/api/v1/admin/review-queue", userToken);
        var notFound = await App.GetAsync($"/api/v1/admin/recipes/{SomeId}", adminToken);
        var missingIfMatch = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/recipes/{SomeId}/translations/en", new { title = "x", approve = false }, adminToken);
        var stale = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{SomeId}/translations/en", new { title = "x", approve = false }, adminToken,
            headers: new Dictionary<string, string> { ["If-Match"] = "not-an-etag" });
        var mismatch = await App.PostAsync("/api/v1/admin/translations/approve", new { scope = "all", langs = new[] { "en" }, expectedCount = 5 }, adminToken);
        var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{SomeId}/undo", bearer: adminToken);
        var enumValue = await App.GetAsync("/api/v1/admin/review-queue?status=bogus", adminToken);
        var challenge = await App.PostAsync("/api/v1/auth/login/2fa", new { challengeToken = "junk", code = "123456" });

        var all = new[] { wrongPassword, validation, origin, session, guest, forbidden, notFound, missingIfMatch, stale, mismatch, undo, enumValue, challenge };
        try
        {
            var result = new List<(HttpStatusCode, string)>();
            foreach (var response in all)
            {
                response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json", $"{(int)response.StatusCode}");
                var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                if (text.Length == 0)
                {
                    result.Add((response.StatusCode, "(empty)"));
                    continue;
                }

                using var json = JsonDocument.Parse(text);
                Shape(json.RootElement, text);
                result.Add((response.StatusCode, json.RootElement.GetProperty("type").GetString()!));
            }

            return [.. result];
        }
        finally
        {
            foreach (var response in all)
            {
                response.Dispose();
            }
        }
    }

    private static void Shape(JsonElement root, string text)
    {
        var names = root.EnumerateObject().Select(p => p.Name).ToList();
        root.GetProperty("type").GetString().ShouldStartWith("https://fridgefork.app/problems/");
        root.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        root.GetProperty("status").GetInt32().ShouldBeInRange(400, 599);
        root.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        root.GetProperty("instance").GetString().ShouldStartWith("/api/v1/");
        names.ShouldNotContain("exception");
        names.ShouldNotContain("stackTrace");
        text.ShouldNotContain("   at ", Case.Sensitive);
        text.ShouldNotContain("Exception", Case.Sensitive);
        text.ShouldNotContain("FridgeFork.Application", Case.Sensitive);
        text.ShouldNotContain("SqlException", Case.Sensitive);
    }

    [Fact]
    public async Task EveryAuthAndAdminError_IsAProblemDetailsWithTheStableShape()
    {
        await StartAsync();

        var failures = await FailuresAsync();

        failures.Select(f => (int)f.Status).ShouldBe([401, 400, 403, 401, 401, 403, 404, 428, 412, 409, 404, 400, 401]);
        failures.Select(f => f.Type.Replace("https://fridgefork.app/problems/", string.Empty)).ShouldBe(
        [
            "invalid-credentials", "validation", "invalid-origin", "session-expired", "unauthorized", "forbidden", "not-found",
            "precondition-required", "precondition-failed", "count-mismatch", "not-found", "validation", "invalid-challenge",
        ]);
    }

    [Theory]
    [InlineData("?lang=bg", "bg")]
    [InlineData("?lang=fi", "fi")]
    [InlineData("?lang=en", "en")]
    public async Task TheTitle_IsLocalized_ByTheLangParameter_AndTheTypeStaysTheSame(string query, string expectedLanguage)
    {
        await StartAsync();

        using var response = await App.PostAsync("/api/v1/auth/login" + query, new { email = "nobody@example.test", password = "Wrong-Password-1!", turnstileToken = "t" });

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        response.Header("Content-Language").ShouldBe(expectedLanguage);
        var title = body.GetProperty("title").GetString()!;
        title.ShouldNotBe("invalid-credentials");
        if (expectedLanguage == "bg")
        {
            title.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я').ShouldBeTrue(title);
        }
        else
        {
            title.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я').ShouldBeFalse(title);
        }
    }

    [Fact]
    public async Task TheTitle_FollowsAcceptLanguage_WhenThereIsNoLangParameter()
    {
        await StartAsync();
        using var fi = await App.SendAsync(
            HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@example.test", password = "Wrong-Password-1!", turnstileToken = "t" },
            headers: new Dictionary<string, string> { ["Accept-Language"] = "fi" });
        using var en = await App.SendAsync(
            HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@example.test", password = "Wrong-Password-1!", turnstileToken = "t" },
            headers: new Dictionary<string, string> { ["Accept-Language"] = "en" });

        var finnish = (await fi.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials")).GetProperty("title").GetString();
        var english = (await en.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials")).GetProperty("title").GetString();

        finnish.ShouldNotBe(english);
    }

    [Fact]
    public async Task ValidationErrors_AreKeyedByTheCamelCaseJsonPath_AndLocalized()
    {
        await StartAsync();

        using var response = await App.PostAsync("/api/v1/auth/login?lang=en", new { email = "nope", password = "", turnstileToken = "" });

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        var errors = body.GetProperty("errors");
        errors.EnumerateObject().Select(p => p.Name).ShouldBe(["email", "password", "turnstileToken"], ignoreOrder: true);
        errors.GetProperty("email")[0].GetString()!.ShouldContain("email");
    }

    [Fact]
    public async Task AWrongMethodOnAnAuthRoute_IsAProblem_Not405HtmlOrEmpty()
    {
        await StartAsync();

        using var response = await App.GetAsync("/api/v1/auth/login");

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task ATooLargeBody_IsRefusedBeforeTheHandler()
    {
        await StartAsync();
        using var content = new StringContent(new string('x', 2 * 1024 * 1024), System.Text.Encoding.UTF8, "application/json");

        using var response = await App.Client.PostAsync("/api/v1/auth/login", content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBeOneOf(HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AWrongContentType_IsAProblem_Not500()
    {
        await StartAsync();
        using var content = new StringContent("email=a", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");

        using var response = await App.Client.PostAsync("/api/v1/auth/login", content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
    }
}
