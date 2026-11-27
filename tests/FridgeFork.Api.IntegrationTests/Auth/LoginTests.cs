using System.Globalization;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>POST /auth/login for users without 2FA: the session, the refresh cookie, failures, lockout and audit.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class LoginTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string LoginPath = "/api/v1/auth/login";

    [Fact]
    public async Task Login_SignsTheUserIn_WithAnAccessTokenAndTheUserInTheBody()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var response = await App.LoginRawAsync(user.Email, user.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("status").GetString().ShouldBe("signedIn");
        json.GetProperty("challenge").ValueKind.ShouldBe(JsonValueKind.Null);
        var session = json.GetProperty("session");
        session.GetProperty("accessToken").GetString().ShouldNotBeNullOrWhiteSpace();
        session.GetProperty("idleTimeoutMinutes").ValueKind.ShouldBe(JsonValueKind.Null);
        var expires = session.GetProperty("expiresAt").GetDateTimeOffset();
        (expires - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15.5));
        var me = session.GetProperty("user");
        me.GetProperty("id").GetGuid().ShouldBe(user.Id);
        me.GetProperty("email").GetString().ShouldBe(user.Email);
        me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["User"]);
        me.GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Login_SetsTheRefreshCookie_HttpOnlySecureSameSiteStrict_OnTheRefreshPathOnly()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var response = await App.LoginRawAsync(user.Email, user.Password);

        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        cookie.Name.ShouldBe("__Secure-ff-refresh");
        cookie.HttpOnly.ShouldBeTrue();
        cookie.Secure.ShouldBeTrue();
        cookie.SameSite.ShouldBe("strict", StringCompareShould.IgnoreCase);
        cookie.Path.ShouldBe("/api/v1/auth/refresh");
        cookie.Value.Length.ShouldBeGreaterThanOrEqualTo(43);
        // Users stay signed in for 14 days.
        var expires = cookie.Expires.ShouldNotBeNull();
        (expires - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromDays(13.9), TimeSpan.FromDays(14.1));
    }

    [Fact]
    public async Task Login_NeverPutsTheRefreshTokenInTheBody()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var response = await App.LoginRawAsync(user.Email, user.Password);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        body.ShouldNotContain(cookie.Value);
        body.ShouldNotContain(user.Password);
    }

    [Fact]
    public async Task Login_IsNotCached()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var response = await App.LoginRawAsync(user.Email, user.Password);

        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }

    [Fact]
    public async Task Login_EmailIsCaseInsensitive_AndTrimmed()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var response = await App.LoginRawAsync("  " + user.Email.ToUpperInvariant() + " ", user.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WrongPassword_And_UnknownEmail_GiveTheSameAnswer_NoAccountEnumeration()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var wrongPassword = await App.LoginRawAsync(user.Email, "Not-The-Password-1!");
        using var unknownEmail = await App.LoginRawAsync("nobody-" + Guid.NewGuid().ToString("N") + "@example.test", "Not-The-Password-1!");

        var a = await wrongPassword.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        var b = await unknownEmail.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        a.GetProperty("title").GetString().ShouldBe(b.GetProperty("title").GetString());
        a.GetProperty("status").GetInt32().ShouldBe(b.GetProperty("status").GetInt32());
        a.TryGetProperty("detail", out _).ShouldBe(b.TryGetProperty("detail", out _));
        a.EnumerateObject().Select(p => p.Name).Order().ShouldBe(b.EnumerateObject().Select(p => p.Name).Order());
        TestApp.RefreshCookieOf(wrongPassword).ShouldBeNull();
        TestApp.RefreshCookieOf(unknownEmail).ShouldBeNull();
    }

    [Theory]
    [InlineData("", "Password-1234!", "email")]
    [InlineData("not-an-email", "Password-1234!", "email")]
    [InlineData("a@example.test", "", "password")]
    public async Task Login_ValidatesTheBody_With400(string email, string password, string field)
    {
        await StartAsync();

        using var response = await App.LoginRawAsync(email, password);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(field);
    }

    [Fact]
    public async Task Login_WithoutATurnstileToken_Is400Validation()
    {
        await StartAsync();

        using var response = await App.PostAsync(LoginPath, new { email = "a@example.test", password = "x", turnstileToken = "" });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("turnstileToken");
    }

    [Fact]
    public async Task Login_WithAnEmptyObject_ReportsEveryMissingField()
    {
        await StartAsync();

        using var response = await App.PostAsync(LoginPath, new { });

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["email", "password", "turnstileToken"], ignoreOrder: true);
    }

    [Fact]
    public async Task Login_WithMalformedJson_Is400Problem_NotAnException()
    {
        await StartAsync();
        using var content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");

        using var response = await App.Client.PostAsync(LoginPath, content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    // ---------------------------------------------------------------- lockout

    [Fact]
    public async Task FiveWrongPasswords_ThrottleTheAccount_429LockedOut_WithRetryAfterUpTo30Seconds()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
            await failed.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        }

        using var fifth = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");

        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        var retryAfter = int.Parse(fifth.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture);
        // The first throttle step is 30 seconds (the old fixed 15-minute lockout is gone).
        retryAfter.ShouldBeInRange(1, 30);
    }

    [Fact]
    public async Task WhileLockedOut_TheCorrectPasswordIsStill429_AndNoSessionIsIssued()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        }

        using var correct = await App.LoginRawAsync(user.Email, user.Password);

        await correct.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        correct.Header("Retry-After").ShouldNotBeNull();
        TestApp.RefreshCookieOf(correct).ShouldBeNull();
    }

    [Fact]
    public async Task ALockedAccount_CanSignInAgain_AfterTheLockoutEnds()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        }

        // The lockout is judged on the API's injected clock, so move that clock past the 30-second throttle.
        App.Clock.Advance(TimeSpan.FromSeconds(31));

        using var response = await App.LoginRawAsync(user.Email, user.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ASuccessfulLogin_ResetsTheFailureCounter()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        }

        using var success = await App.LoginRawAsync(user.Email, user.Password);
        using var fail = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");

        success.StatusCode.ShouldBe(HttpStatusCode.OK);
        await fail.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
    }

    [Fact]
    public async Task LockingOneAccount_DoesNotLockAnother()
    {
        await StartAsync();
        var victim = await App.CreateUserAsync();
        var other = await App.CreateUserAsync();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var failed = await App.LoginRawAsync(victim.Email, "Wrong-Password-1!");
        }

        using var response = await App.LoginRawAsync(other.Email, other.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ALockout_DoesNotEndTheExistingSession_OfTheLockedUser()
    {
        // Otherwise anyone could sign a user out by failing five logins.
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        }

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);
        using var refreshed = await App.RefreshAsync(session.RefreshToken);

        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- audit

    [Fact]
    public async Task Login_Audits_Success_Failure_AndLockout_WithoutSecrets()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var success = await App.LoginRawAsync(user.Email, user.Password);
        using var unknown = await App.LoginRawAsync("ghost@example.test", "Ghost-Password-1!");
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var failed = await App.LoginRawAsync(user.Email, "Wrong-Password-1!");
        }

        var logins = await App.AuditAsync("auth.login");
        var failures = await App.AuditAsync("auth.login-failed");
        var lockouts = await App.AuditAsync("auth.lockout");

        var login = logins.ShouldHaveSingleItem();
        login.ActorId.ShouldBe(user.Id);
        login.TargetType.ShouldBe("User");
        login.TargetId.ShouldBe(user.Id.ToString());
        login.At.ShouldBe(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        failures.Count.ShouldBe(6); // the unknown e-mail and five wrong passwords
        failures.Count(f => f.ActorId is null).ShouldBe(1);
        failures.Where(f => f.ActorId is null).Single().DetailsJson.ShouldNotBeNull().ShouldContain("unknown-user");
        failures.Where(f => f.ActorId == user.Id).ShouldAllBe(f => f.DetailsJson != null && (f.DetailsJson.Contains("bad-password") || f.DetailsJson.Contains("locked-out")));
        var lockout = lockouts.ShouldHaveSingleItem();
        lockout.ActorId.ShouldBe(user.Id);
        JsonDocument.Parse(lockout.DetailsJson.ShouldNotBeNull()).RootElement.GetProperty("delaySeconds").GetInt32().ShouldBeInRange(29, 30);

        foreach (var row in await App.AuditAsync())
        {
            var text = string.Join(' ', row.DetailsJson, row.TargetId, row.Ip);
            text.ShouldNotContain(user.Email, Case.Insensitive);
            text.ShouldNotContain("ghost@example.test", Case.Insensitive);
            text.ShouldNotContain("Password-1", Case.Sensitive);
        }
    }

    [Fact]
    public async Task Login_Audit_NamesTheRoles()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var success = await App.LoginRawAsync(user.Email, user.Password);

        var login = (await App.AuditAsync("auth.login")).ShouldHaveSingleItem();

        login.DetailsJson.ShouldNotBeNull().ShouldContain("User");
    }
}
