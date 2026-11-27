using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>Admins sign in with a TOTP code, enrol an authenticator at first sign-in, and are locked out like everyone else.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class AdminTwoFactorTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string TwoFactorPath = "/api/v1/auth/login/2fa";
    private const string EnrolStartPath = "/api/v1/auth/2fa/enrol/start";
    private const string EnrolConfirmPath = "/api/v1/auth/2fa/enrol/confirm";

    // ---------------------------------------------------------------- the TOTP step

    [Fact]
    public async Task AdminLogin_AsksForTheCode_AndIssuesNoCookieAndNoSession()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);

        using var response = await App.LoginRawAsync(admin.Email, admin.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        json.GetProperty("session").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        json.GetProperty("challenge").GetProperty("token").GetString().ShouldNotBeNullOrWhiteSpace();
        var expires = json.GetProperty("challenge").GetProperty("expiresAt").GetDateTimeOffset();
        (expires - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.5));
        TestApp.RefreshCookieOf(response).ShouldBeNull();
        (await App.AuditAsync("auth.login")).ShouldBeEmpty("the password alone is not a sign-in for an admin");
    }

    [Fact]
    public async Task ACorrectCode_SignsTheAdminIn_WithTheIdleTimeoutAndTheRoles()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("idleTimeoutMinutes").GetInt32().ShouldBe(30);
        json.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["Admin"]);
        json.GetProperty("user").GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        // Admin refresh tokens are short: one access-token lifetime plus the idle timeout.
        (cookie.Expires!.Value - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromMinutes(44), TimeSpan.FromMinutes(46));
        var login = (await App.AuditAsync("auth.login")).ShouldHaveSingleItem();
        login.ActorId.ShouldBe(admin.Id);
        login.DetailsJson.ShouldNotBeNull().ShouldContain("Admin");
    }

    [Fact]
    public async Task TheAdminAccessToken_ReachesTheAdminEndpoints()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await App.GetAsync("/api/v1/admin/review-queue", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AWrongCode_Is401InvalidCode_NoSession_AndAuditedAsAFailure()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
        var failure = (await App.AuditAsync("auth.login-failed")).ShouldHaveSingleItem();
        failure.ActorId.ShouldBe(admin.Id);
        failure.DetailsJson.ShouldNotBeNull().ShouldContain("bad-code");
        (await App.AuditAsync("auth.login")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AReplayedCode_Is401InvalidCode_ACodeWorksOnce()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var code = Totp.Code(admin.TotpKey!);
        var first = await App.StartAdminLoginAsync(admin);
        using var accepted = await App.PostAsync(TwoFactorPath, new { challengeToken = first, code });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);

        var second = await App.StartAdminLoginAsync(admin);
        using var replay = await App.PostAsync(TwoFactorPath, new { challengeToken = second, code });

        await replay.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(replay).ShouldBeNull();

        // A fresh code of the next step still works.
        using var next = await App.PostAsync(TwoFactorPath, new { challengeToken = second, code = Totp.Code(admin.TotpKey!, 1) });
        next.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    [InlineData("")]
    public async Task ACodeThatIsNotSixDigits_Is400Validation_AndDoesNotCountAsAFailure(string code)
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("code");
        (await App.AuditAsync("auth.login-failed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task FiveWrongCodes_LockTheAdmin_EvenWithTheCorrectPasswordAfterwards()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);
        HttpResponseMessage last = null!;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            last = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });
        }

        await last.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        int.Parse(last.Header("Retry-After").ShouldNotBeNull(), System.Globalization.CultureInfo.InvariantCulture).ShouldBeInRange(1, 30);
        last.Dispose();

        using var password = await App.LoginRawAsync(admin.Email, admin.Password);
        await password.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        using var rightCode = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });
        await rightCode.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        (await App.AuditAsync("auth.lockout")).ShouldHaveSingleItem().ActorId.ShouldBe(admin.Id);
    }

    // ---------------------------------------------------------------- challenge tokens are single purpose

    [Fact]
    public async Task ATwoFactorChallenge_CannotBeUsedForEnrolment()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });

        await start.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        await confirm.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        TestApp.RefreshCookieOf(confirm).ShouldBeNull();
    }

    [Fact]
    public async Task AnEnrolmentChallenge_CannotBeUsedForTheTwoFactorStep()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = "123456" });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("CfDJ8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task AGarbageChallenge_Is401InvalidChallenge_OnEveryStep(string challenge)
    {
        await StartAsync();

        using var twoFactor = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = "123456" });
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = "123456" });

        await twoFactor.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        await start.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        await confirm.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }

    [Fact]
    public async Task AChallenge_Expires_AfterFiveMinutes()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        // Data Protection checks the expiry against the real clock, so issue the challenge "in the past":
        // it was valid for five minutes, starting ten minutes ago.
        App.Clock.Advance(TimeSpan.FromMinutes(-10));
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }

    [Fact]
    public async Task AChallenge_OfOneAdmin_DoesNotSignInAnother()
    {
        await StartAsync();
        var alice = await App.CreateUserAsync(Roles.Admin);
        var bob = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(alice);

        using var response = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(bob.TotpKey!) });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
    }

    [Fact]
    public async Task ANormalUser_HasNoEnrolment_AndCannotStartOne()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var login = await App.LoginRawAsync(user.Email, user.Password);
        TestApp.RefreshCookieOf(login).ShouldNotBeNull();

        // A user's access token is not a challenge.
        var accessToken = (await TestApp.JsonAsync(login)).GetProperty("session").GetProperty("accessToken").GetString()!;
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = accessToken });

        await start.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }

    // ---------------------------------------------------------------- enrolment

    [Fact]
    public async Task AnAdminWithoutAnAuthenticator_MustEnrol_NoSessionUntilThen()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var login = await App.LoginRawAsync(admin.Email, admin.Password);

        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        json.GetProperty("session").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        TestApp.RefreshCookieOf(login).ShouldBeNull();
    }

    [Fact]
    public async Task Enrolment_ShowsTheKeyAndTheOtpauthUri_AndShowsTheSameKeyAgain()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;

        using var first = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        using var second = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        var a = await TestApp.JsonAsync(first);
        var b = await TestApp.JsonAsync(second);
        a.GetProperty("sharedKey").GetString().ShouldNotBeNullOrWhiteSpace();
        a.GetProperty("sharedKey").GetString().ShouldBe(b.GetProperty("sharedKey").GetString());
        a.GetProperty("digits").GetInt32().ShouldBe(6);
        a.GetProperty("periodSeconds").GetInt32().ShouldBe(30);
        var uri = a.GetProperty("authenticatorUri").GetString()!;
        uri.ShouldStartWith("otpauth://totp/");
        uri.ShouldContain("issuer=FridgeFork");
        uri.ShouldContain("secret=");
        Uri.UnescapeDataString(uri).ShouldContain(admin.Email);
    }

    [Fact]
    public async Task Enrolment_ConfirmedWithAFirstCode_EndsWithASession_AndAuditsTheEnrolment()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;

        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = Totp.Code(key) });

        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);
        var session = await TestApp.JsonAsync(confirm);
        session.GetProperty("accessToken").GetString().ShouldNotBeNullOrWhiteSpace();
        session.GetProperty("idleTimeoutMinutes").GetInt32().ShouldBe(30);
        session.GetProperty("user").GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
        TestApp.RefreshCookieOf(confirm).ShouldNotBeNull();
        var enrolled = (await App.AuditAsync("auth.2fa-enrolled")).ShouldHaveSingleItem();
        enrolled.ActorId.ShouldBe(admin.Id);
        (await App.AuditAsync("auth.login")).ShouldHaveSingleItem().ActorId.ShouldBe(admin.Id);

        // The new session is an MFA session.
        using var queue = await App.GetAsync("/api/v1/admin/review-queue", session.GetProperty("accessToken").GetString());
        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AfterEnrolment_TheNextLoginNeedsTheCode()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;
        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = Totp.Code(key) });
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var again = await App.LoginRawAsync(admin.Email, admin.Password);

        (await TestApp.JsonAsync(again)).GetProperty("status").GetString().ShouldBe("twoFactorRequired");
    }

    [Fact]
    public async Task Enrolment_WithAWrongCode_Is401_NoSession_And2FaStaysOff()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;

        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = Totp.WrongCode(key) });

        await confirm.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(confirm).ShouldBeNull();
        (await App.AuditAsync("auth.2fa-enrolled")).ShouldBeEmpty();
        using var again = await App.LoginRawAsync(admin.Email, admin.Password);
        (await TestApp.JsonAsync(again)).GetProperty("status").GetString().ShouldBe("enrolmentRequired");
    }

    [Fact]
    public async Task Enrolment_ConfirmWithoutStartingFirst_IsRefused()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;

        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = "123456" });

        await confirm.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }

    [Fact]
    public async Task AnEnrolmentChallenge_IsUseless_OnceTheAdminIsEnrolled()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(admin.Email, admin.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;
        using var start = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;
        using var confirm = await App.PostAsync(EnrolConfirmPath, new { challengeToken = challenge, code = Totp.Code(key) });
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Re-using the same challenge must not reveal the key or re-enrol: an attacker with the password only
        // gets the key while no authenticator is confirmed.
        using var restart = await App.PostAsync(EnrolStartPath, new { challengeToken = challenge });

        await restart.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
    }
}
