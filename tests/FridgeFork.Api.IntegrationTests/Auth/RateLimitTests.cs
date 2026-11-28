using System.Globalization;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// The per-IP request limits on <c>/auth/*</c> (<c>RateLimits:Auth:PermitLimit</c> for sign-in steps,
/// <c>RateLimits:AuthSession:PermitLimit</c> for refresh and logout). In Testing they default to 1,000 a minute, so each
/// test sets its own low limit.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RateLimitTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static IReadOnlyDictionary<string, string?> Limits(int auth, int session) => new Dictionary<string, string?>
    {
        ["RateLimits:Auth:PermitLimit"] = auth.ToString(CultureInfo.InvariantCulture),
        ["RateLimits:AuthSession:PermitLimit"] = session.ToString(CultureInfo.InvariantCulture),
    };

    [Fact]
    public async Task SignInSteps_Over_TheLimit_Get429TooManyRequests_WithRetryAfter()
    {
        await StartAsync(settings: Limits(auth: 3, session: 1000));
        var email = "nobody-" + Guid.NewGuid().ToString("N") + "@example.test"; // unknown: fails without locking anything

        for (var i = 0; i < 3; i++)
        {
            using var allowed = await App.LoginRawAsync(email, "Wrong-Password-1!");
            allowed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"request {i + 1}");
        }

        using var limited = await App.LoginRawAsync(email, "Wrong-Password-1!");

        await limited.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        var retryAfter = int.Parse(limited.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture);
        retryAfter.ShouldBeInRange(1, 60);
    }

    [Fact]
    public async Task TheLimit_IsSharedByLoginTheTwoFactorStepAndEnrolment()
    {
        await StartAsync(settings: Limits(auth: 3, session: 1000));

        using var login = await App.LoginRawAsync("nobody@example.test", "Wrong-Password-1!");
        using var twoFactor = await App.PostAsync("/api/v1/auth/login/2fa", new { challengeToken = "x", code = "123456" });
        using var enrol = await App.PostAsync("/api/v1/auth/2fa/enrol/start", new { challengeToken = "x" });
        using var fourth = await App.PostAsync("/api/v1/auth/2fa/enrol/confirm", new { challengeToken = "x", code = "123456" });

        login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        twoFactor.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        enrol.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await fourth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
    }

    [Fact]
    public async Task ARejectedRequest_NeverReachesTheHandler_SoNoFailureIsCountedOrAudited()
    {
        await StartAsync(settings: Limits(auth: 1, session: 1000));
        var user = await App.CreateUserAsync();
        using var first = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");

        using var limited = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await App.AuditAsync("auth.login-failed")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task RefreshAndLogout_HaveTheirOwnLimit_AndSignInKeepsWorking()
    {
        await StartAsync(settings: Limits(auth: 1000, session: 2));
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var first = await App.RefreshAsync("garbage");
        using var second = await App.RefreshAsync("garbage");
        using var third = await App.RefreshAsync(session.RefreshToken);
        using var logout = await App.PostAsync("/api/v1/auth/logout", bearer: session.AccessToken);

        first.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        second.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        logout.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "refresh and logout share one bucket");
        using var login = await App.LoginRawAsync("nobody@example.test", "Wrong-Password-1!");
        login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task OtherEndpoints_AreNotRateLimitedByTheAuthPolicies()
    {
        await StartAsync(settings: Limits(auth: 1, session: 1));
        var admin = await App.CreateUserAsync(FridgeFork.Domain.Common.Roles.Admin);

        // One sign-in uses the whole auth budget; reading with a token does not touch it.
        var challenge = await App.StartAdminLoginAsync(admin);
        challenge.ShouldNotBeNullOrWhiteSpace();
        for (var i = 0; i < 5; i++)
        {
            using var response = await App.GetAsync("/api/v1/site-status");
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task InTestingTheDefaultLimitIsHigh_SoOrdinarySuiteTrafficIsNeverBlocked()
    {
        await StartAsync();
        var email = "nobody-" + Guid.NewGuid().ToString("N") + "@example.test";

        for (var i = 0; i < 30; i++)
        {
            using var response = await App.LoginRawAsync(email, "Wrong-Password-1!");
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"request {i + 1}");
        }
    }
}
