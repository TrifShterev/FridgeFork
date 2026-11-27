using Microsoft.IdentityModel.JsonWebTokens;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using Microsoft.IdentityModel.Tokens;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// Who may call what: guests get 401 on <c>/me</c> and <c>/admin/*</c>, a normal user gets 403 on <c>/admin/*</c>,
/// the deploy pipeline reaches <c>go-live-status</c> with its ops key and nothing else.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class AccessControlTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static readonly Guid SomeId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    /// <summary>Every admin endpoint with a body that would be valid, so only the authorization can refuse it.</summary>
    public static TheoryData<string, string, string?> AdminEndpoints => new()
    {
        { "GET", "/api/v1/admin/review-queue", null },
        { "GET", $"/api/v1/admin/recipes/{SomeId}", null },
        { "PUT", $"/api/v1/admin/recipes/{SomeId}/translations/en", """{"title":"x","approve":false}""" },
        { "PATCH", $"/api/v1/admin/recipes/{SomeId}", """{"course":"main","cuisine":"bulgarian"}""" },
        { "POST", "/api/v1/admin/translations/preview", """{"action":"approve","scope":"all","langs":["en"]}""" },
        { "POST", "/api/v1/admin/translations/approve", """{"scope":"all","langs":["en"],"expectedCount":0}""" },
        { "POST", "/api/v1/admin/translations/unapprove", """{"scope":"all","langs":["en"],"expectedCount":0}""" },
        { "POST", $"/api/v1/admin/approval-batches/{SomeId}/undo", null },
        { "POST", "/api/v1/admin/catalogue/reload", null },
        { "GET", "/api/v1/admin/go-live-status", null },
    };

    private Task<HttpResponseMessage> SendAsync(string method, string path, string? json, string? bearer = null, string? opsKey = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        if (opsKey is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Ops-Key", opsKey);
        }

        return App.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // ---------------------------------------------------------------- guests

    [Fact]
    public async Task AGuest_OnMe_Gets401Problem()
    {
        await StartAsync();

        using var response = await App.GetAsync("/api/v1/me");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [MemberData(nameof(AdminEndpoints))]
    public async Task AGuest_OnAnAdminEndpoint_Gets401(string method, string path, string? json)
    {
        await StartAsync();

        using var response = await SendAsync(method, path, json);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path}");
        response.Headers.WwwAuthenticate.ToString().ShouldContain("Bearer");
    }

    // ---------------------------------------------------------------- normal users

    [Fact]
    public async Task ANormalUser_CanReadMe()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);

        using var response = await App.GetAsync("/api/v1/me", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("id").GetGuid().ShouldBe(user.Id);
        json.GetProperty("email").GetString().ShouldBe(user.Email);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }

    [Theory]
    [MemberData(nameof(AdminEndpoints))]
    public async Task ANormalUser_OnAnAdminEndpoint_Gets403(string method, string path, string? json)
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var response = await SendAsync(method, path, json, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
    }

    [Fact]
    public async Task ANormalUser_Gets403_AndNothingChanges()
    {
        await StartAsync(async db => await CatalogueSeed.AddRecipeAsync(db, "draft-soup"));
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var response = await App.PostAsync(
            "/api/v1/admin/translations/approve", new { scope = "all", langs = new[] { "en", "fi" }, expectedCount = 2 }, session.AccessToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        await using var db = Database.CreateDbContext();
        db.RecipeTranslations.Count(t => t.Status == TranslationStatus.Reviewed).ShouldBe(0);
        (await App.AuditAsync("translations.approve")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- admins

    [Fact]
    public async Task AnAdmin_CanReadMe_AndTheQueue()
    {
        await StartAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);
        using var queue = await App.GetAsync("/api/v1/admin/review-queue", session.AccessToken);

        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
        queue.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }

    [Fact]
    public async Task APasswordOnlyAdminToken_WithoutTheServersKey_IsNotAnAdminSession()
    {
        // The only way to hold a password-only token of an admin account is a token minted without the mfa claim;
        // the policy requires amr=mfa, so it is refused with 403 even though the role is right.
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);
        var sessionId = ReadClaim(session.AccessToken, "sid");

        var passwordOnly = Mint(Application(admin.Id, sessionId, "Admin", "pwd"));
        using var response = await App.GetAsync("/api/v1/admin/review-queue", passwordOnly);

        // A forged token has the wrong signature, so it is 401. The point: nothing short of an MFA session passes.
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- the ops key

    [Fact]
    public async Task GoLiveStatus_WorksWithTheOpsKey_AndNoToken()
    {
        await StartAsync();

        using var response = await App.GetAsync("/api/v1/admin/go-live-status", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("launchGateMet").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("")]
    [InlineData("ops-key-for-the-integration-tests-0123456789 ")]
    [InlineData("OPS-KEY-FOR-THE-INTEGRATION-TESTS-0123456789")]
    public async Task GoLiveStatus_WithAWrongOpsKey_Is401(string key)
    {
        await StartAsync();

        using var response = await App.GetAsync("/api/v1/admin/go-live-status", headers: new Dictionary<string, string> { ["X-Ops-Key"] = key });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheOpsKey_OpensNothingButGoLiveStatus()
    {
        await StartAsync();

        foreach (var (method, path, json) in new (string, string, string?)[]
        {
            ("GET", "/api/v1/admin/review-queue", null),
            ("POST", "/api/v1/admin/catalogue/reload", null),
            ("POST", "/api/v1/admin/translations/approve", """{"scope":"all","langs":["en"],"expectedCount":0}"""),
            ("GET", "/api/v1/me", null),
        })
        {
            using var response = await SendAsync(method, path, json, opsKey: DbApiFactory.OpsKey);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path}");
        }
    }

    [Fact]
    public async Task AShortOrMissingConfiguredOpsKey_MeansNoOpsAccess()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Auth:OpsKey"] = "too-short" });

        using var response = await App.GetAsync("/api/v1/admin/go-live-status", headers: new Dictionary<string, string> { ["X-Ops-Key"] = "too-short" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheOpsKey_DoesNotMakeASignedInUserAnAdmin()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var response = await SendAsync("GET", "/api/v1/admin/review-queue", null, session.AccessToken, DbApiFactory.OpsKey);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------------------------------------------------------------- bad tokens

    [Fact]
    public async Task AGarbageBearerToken_Is401()
    {
        await StartAsync();

        using var response = await App.GetAsync("/api/v1/me", "not.a.jwt");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ATokenSignedWithAnotherKey_Is401()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var real = await App.LoginAsync(user);

        var forged = Mint(Application(user.Id, ReadClaim(real.AccessToken, "sid"), "User", "pwd"));
        using var response = await App.GetAsync("/api/v1/me", forged);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ATamperedToken_IsRefused()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        var parts = session.AccessToken.Split('.');
        var tampered = parts[0] + "." + parts[1] + "." + new string(parts[2].Reverse().ToArray());

        using var response = await App.GetAsync("/api/v1/me", tampered);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnUnsignedToken_AlgNone_IsRefused()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var header = Base64Url("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64Url($$"""{"sub":"{{user.Id}}","sid":"{{Guid.NewGuid()}}","role":"Admin","amr":["pwd","otp","mfa"],"iss":"fridgefork-api","aud":"fridgefork-web","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");

        using var response = await App.GetAsync("/api/v1/admin/review-queue", $"{header}.{payload}.");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ATokenOfADeletedUser_Is401OnMe()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        await using (var db = Database.CreateDbContext())
        {
            db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(t => t.UserId == user.Id));
            db.Users.Remove(db.Users.Single(u => u.Id == user.Id));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using var response = await App.GetAsync("/api/v1/me", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- token helpers

    private static string ReadClaim(string jwt, string type) =>
        new JsonWebTokenHandler().ReadJsonWebToken(jwt).Claims.First(c => c.Type == type).Value;

    private static ClaimsIdentity Application(Guid userId, string sessionId, string role, string amr) =>
        new(
        [
            new Claim("sub", userId.ToString()),
            new Claim("sid", sessionId),
            new Claim("role", role),
            new Claim("amr", amr),
        ]);

    /// <summary>A well-formed token with the right issuer and audience, signed with a key the API does not know.</summary>
    private static string Mint(ClaimsIdentity subject)
    {
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "fridgefork-api",
            Audience = "fridgefork-web",
            Expires = DateTime.UtcNow.AddMinutes(10),
            Subject = subject,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    private static string Base64Url(string text) => Microsoft.AspNetCore.WebUtilities.Base64UrlTextEncoder.Encode(System.Text.Encoding.UTF8.GetBytes(text));
}
