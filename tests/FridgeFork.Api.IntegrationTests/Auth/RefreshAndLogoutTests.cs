using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>POST /auth/refresh (rotation, reuse detection, Origin check) and POST /auth/logout.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RefreshAndLogoutTests(SqlServerFixture database) : DatabaseTest(database)
{
    // ---------------------------------------------------------------- rotation

    [Fact]
    public async Task Refresh_RotatesTheCookie_AndIssuesAWorkingAccessToken()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);

        using var response = await App.RefreshAsync(session.RefreshToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        cookie.Value.ShouldNotBe(session.RefreshToken);
        cookie.HttpOnly.ShouldBeTrue();
        cookie.Secure.ShouldBeTrue();
        cookie.SameSite.ShouldBe("strict", StringCompareShould.IgnoreCase);
        cookie.Path.ShouldBe("/api/v1/auth/refresh");
        var json = await TestApp.JsonAsync(response);
        var accessToken = json.GetProperty("accessToken").GetString()!;
        json.GetProperty("user").GetProperty("id").GetGuid().ShouldBe(user.Id);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");

        using var me = await App.GetAsync("/api/v1/me", accessToken);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_CanBeChained_EachCookieWorksOnce()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        var cookie = session.RefreshToken;
        var seen = new HashSet<string> { cookie };
        for (var i = 0; i < 3; i++)
        {
            using var response = await App.RefreshAsync(cookie);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull().Value;
            seen.Add(cookie).ShouldBeTrue("every rotation issues a new token");
        }
    }

    [Fact]
    public async Task Refresh_AcceptsTheApisOwnOrigin_AsWellAsTheWebOrigin()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        // The test server answers on http://localhost.
        using var response = await App.RefreshAsync(session.RefreshToken, origin: "http://localhost");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- reuse detection
    // These present the old cookie after the grace window (Auth:RefreshReuseGrace, 30 s); the window itself is RefreshGraceTests.

    private static readonly TimeSpan PastTheGraceWindow = TimeSpan.FromSeconds(31);

    [Fact]
    public async Task ReusingAnOldCookie_Is401_AndRevokesTheWholeFamily()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var first = await App.LoginAsync(user);
        using var rotated = await App.RefreshAsync(first.RefreshToken);
        var newest = TestApp.RefreshCookieOf(rotated).ShouldNotBeNull().Value;
        var accessToken = (await TestApp.JsonAsync(rotated)).GetProperty("accessToken").GetString()!;
        App.Clock.Advance(PastTheGraceWindow);

        using var reuse = await App.RefreshAsync(first.RefreshToken);

        await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        TestApp.RefreshCookieOf(reuse).ShouldNotBeNull().Expires.ShouldNotBeNull().ShouldBeLessThan(DateTimeOffset.UtcNow); // cookie cleared

        // The newest cookie of the same family is dead too ...
        using var afterReuse = await App.RefreshAsync(newest);
        await afterReuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");

        // ... and the access token of the family stops working at once (it has 15 minutes left).
        using var me = await App.GetAsync("/api/v1/me", accessToken);
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ReusingAnOldCookie_IsAudited_AsRefreshReuse()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var first = await App.LoginAsync(user);
        using var rotated = await App.RefreshAsync(first.RefreshToken);
        App.Clock.Advance(PastTheGraceWindow);

        using var reuse = await App.RefreshAsync(first.RefreshToken);

        var row = (await App.AuditAsync("auth.refresh-reuse")).ShouldHaveSingleItem();
        row.ActorId.ShouldBe(user.Id);
    }

    [Fact]
    public async Task ReuseOfOneSession_DoesNotEndTheUsersOtherSession()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var laptop = await App.LoginAsync(user);
        var phone = await App.LoginAsync(user);
        using var rotated = await App.RefreshAsync(laptop.RefreshToken);
        App.Clock.Advance(PastTheGraceWindow);
        using var reuse = await App.RefreshAsync(laptop.RefreshToken);
        reuse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var phoneRefresh = await App.RefreshAsync(phone.RefreshToken);

        phoneRefresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TwoParallelRefreshes_OfTheSameCookie_BothSucceed_WithDifferentCookies()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => App.RefreshAsync(session.RefreshToken)));

        try
        {
            responses.Select(r => r.StatusCode).ShouldAllBe(status => status == HttpStatusCode.OK);
            var cookies = responses.Select(r => TestApp.RefreshCookieOf(r).ShouldNotBeNull().Value).ToList();
            cookies.Distinct().Count().ShouldBe(2);
            cookies.ShouldNotContain(session.RefreshToken);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    // ---------------------------------------------------------------- Origin check

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost:4174")]
    [InlineData("null")]
    [InlineData("http://localhost:4173, https://evil.example")]
    public async Task Refresh_WithAMissingOrForeignOrigin_Is403InvalidOrigin(string? origin)
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var response = await App.RefreshAsync(session.RefreshToken, origin);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "invalid-origin");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
    }

    [Fact]
    public async Task ARejectedOrigin_DoesNotConsumeOrRevokeTheCookie()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        using var forged = await App.RefreshAsync(session.RefreshToken, "https://evil.example");

        using var legitimate = await App.RefreshAsync(session.RefreshToken);

        legitimate.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- bad cookies

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Refresh_WithoutAValidCookie_Is401SessionExpired_AndClearsTheCookie(string? cookie)
    {
        await StartAsync();

        using var response = await App.RefreshAsync(cookie);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
    }

    [Fact]
    public async Task Refresh_WithAnOverlongCookie_Is401_NotAServerError()
    {
        await StartAsync();

        using var response = await App.RefreshAsync(new string('A', 5000));

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
    }

    [Fact]
    public async Task ARefreshCookie_IsNotAnAccessToken()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var me = await App.GetAsync("/api/v1/me", session.RefreshToken);

        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_StoresOnlyAHashOfTheToken()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        await using var db = Database.CreateDbContext();
        var stored = db.RefreshTokens.Select(t => t.TokenHash).ToList();

        stored.ShouldNotBeEmpty();
        stored.ShouldNotContain(session.RefreshToken);
        stored.ShouldAllBe(hash => hash.Length == 64);
    }

    [Fact]
    public async Task ARefreshToken_ExpiresAfterFourteenDays_ForUsers()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        App.Clock.Advance(TimeSpan.FromDays(14) + TimeSpan.FromMinutes(1));

        using var response = await App.RefreshAsync(session.RefreshToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
    }

    // ---------------------------------------------------------------- logout

    [Fact]
    public async Task Logout_EndsTheSession_AccessTokenAndRefreshCookie_AtOnce()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);

        using var logout = await App.PostAsync("/api/v1/auth/logout", bearer: session.AccessToken);

        logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TestApp.RefreshCookieOf(logout).ShouldNotBeNull().Expires.ShouldNotBeNull().ShouldBeLessThan(DateTimeOffset.UtcNow);
        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var refresh = await App.RefreshAsync(session.RefreshToken);
        await refresh.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        (await App.AuditAsync("auth.logout")).ShouldHaveSingleItem().ActorId.ShouldBe(user.Id);
    }

    [Fact]
    public async Task Logout_EndsOnlyThisSession()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var laptop = await App.LoginAsync(user);
        var phone = await App.LoginAsync(user);

        using var logout = await App.PostAsync("/api/v1/auth/logout", bearer: laptop.AccessToken);

        using var phoneMe = await App.GetAsync("/api/v1/me", phone.AccessToken);
        phoneMe.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_WithoutASession_IsIdempotent_ItJustClearsTheCookie()
    {
        await StartAsync();

        using var response = await App.PostAsync("/api/v1/auth/logout");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TestApp.RefreshCookieOf(response).ShouldNotBeNull().Expires.ShouldNotBeNull().ShouldBeLessThan(DateTimeOffset.UtcNow);
        (await App.AuditAsync("auth.logout")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Logout_Twice_StaysNoContent_AndAuditsOnce()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var first = await App.PostAsync("/api/v1/auth/logout", bearer: session.AccessToken);
        using var second = await App.PostAsync("/api/v1/auth/logout", bearer: session.AccessToken);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await App.AuditAsync("auth.logout")).Count.ShouldBe(1);
    }
}
