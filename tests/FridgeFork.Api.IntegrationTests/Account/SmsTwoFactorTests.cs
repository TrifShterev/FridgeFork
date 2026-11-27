using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Notifications;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The hidden SMS two-factor authentication (<c>TwoFactor:Sms:Enabled</c>, default off) for User and Pro: enrolment
/// (<c>/me/2fa/sms/start</c> and <c>/confirm</c>), the sign-in code (<c>/auth/login/2fa/sms/send</c> then <c>/auth/login/2fa</c>),
/// the role rule, the send limits, the lockout, the phone-change guard and the localized problems. A capturing
/// <see cref="ISmsSender"/> replaces the transport: no text message and no AI call ever leaves the process.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class SmsTwoFactorTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string StartPath = "/api/v1/me/2fa/sms/start";
    private const string ConfirmPath = "/api/v1/me/2fa/sms/confirm";
    private const string SendPath = "/api/v1/auth/login/2fa/sms/send";
    private const string LoginTwoFactorPath = "/api/v1/auth/login/2fa";
    private const string ProfilePath = "/api/v1/me/profile";

    private CapturingSmsSender Sms => App.Factory.Services.GetRequiredService<CapturingSmsSender>();

    private Task StartSmsAsync(bool enabled = true, IReadOnlyDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["TwoFactor:Sms:Enabled"] = enabled ? "true" : "false" };
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        return StartAccountAsync(
            settings,
            services =>
            {
                services.RemoveAll<ISmsSender>();
                services.AddSingleton<CapturingSmsSender>();
                services.AddSingleton<ISmsSender>(provider => provider.GetRequiredService<CapturingSmsSender>());
            });
    }

    /// <summary>A new account whose 2FA is SMS: start with the password, confirm with the texted code.</summary>
    private async Task<(RegisteredUser User, string[] RecoveryCodes)> EnrolSmsAsync(RegisteredUser? existing = null)
    {
        var user = existing ?? await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        using var confirm = await App.PostAsync(ConfirmPath, new { code = Sms.LastCode() }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
        var codes = (await TestApp.JsonAsync(confirm)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return (user, codes);
    }

    private async Task<string> ChallengeAsync(string email, string password)
    {
        using var login = await App.LoginRawAsync(email, password);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        TestApp.RefreshCookieOf(login).ShouldBeNull("no session before the second step");
        return json.GetProperty("challenge").GetProperty("token").GetString()!;
    }

    private Task<string> ChallengeAsync(RegisteredUser user) => ChallengeAsync(user.Email, user.Password);

    /// <summary>Asks for the sign-in code (asserts 200) and returns it.</summary>
    private async Task<string> SendSignInCodeAsync(string challenge)
    {
        using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });
        send.StatusCode.ShouldBe(HttpStatusCode.OK, await send.Content.ReadAsStringAsync(Token));
        return Sms.LastCode();
    }

    private Task<HttpResponseMessage> LoginTwoFactorAsync(string challenge, string code) =>
        App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code });

    private async Task PromoteAsync(Guid userId, string role)
    {
        await EnsureRolesAsync(role);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        (await users.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    // ---------------------------------------------------------------- the switch

    [Fact]
    public async Task WhileTheSwitchIsExplicitlyOff_AllThreeEndpointsAre404_AndNothingIsSent()
    {
        await StartSmsAsync(enabled: false);
        var user = await RegisterAsync();

        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        using var confirm = await App.PostAsync(ConfirmPath, new { code = "123456" }, user.AccessToken);
        using var send = await App.PostAsync(SendPath, new { challengeToken = "x" });

        await start.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await confirm.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await send.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        Sms.Sent.ShouldBeEmpty();
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBeNull();
    }

    [Fact]
    public async Task TheSwitch_DefaultsToOff_WhenTheSettingIsMissing()
    {
        await StartAccountAsync(); // no TwoFactor:Sms:Enabled at all
        var user = await RegisterAsync();

        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        await start.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Theory]
    [InlineData(false, "POST", "/api/v1/me/2fa/sms/start")]
    [InlineData(false, "POST", "/api/v1/me/2fa/sms/confirm")]
    [InlineData(true, "POST", "/api/v1/me/2fa/sms/start")]
    [InlineData(true, "POST", "/api/v1/me/2fa/sms/confirm")]
    public async Task AGuest_Gets401_OnTheMeSmsRoutes_WhetherTheSwitchIsOnOrOff(bool enabled, string method, string path)
    {
        await StartSmsAsync(enabled);

        using var response = await App.SendAsync(new HttpMethod(method), path, new { password = "x", code = "123456" });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCurrentUser_NeverMentionsSms_EvenWhenTheSwitchIsOn()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();

        var me = await MeAsync(user.AccessToken);

        me.GetRawText().ShouldNotContain("sms", Case.Insensitive, "the feature is hidden from the web app");
        me.GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
    }

    // ---------------------------------------------------------------- enrolment

    [Fact]
    public async Task Start_TextsASixDigitCode_ToTheStoredPhone_AndReturnsAMaskedHint()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();

        using var response = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("phoneHint").GetString().ShouldBe("+**********67");
        json.GetProperty("codeLength").GetInt32().ShouldBe(6);
        json.GetProperty("resendAfterSeconds").GetInt32().ShouldBe(30);
        var sent = Sms.Sent.ShouldHaveSingleItem();
        sent.To.ShouldBe("+359881234567");
        Sms.LastCode().ShouldMatch("^[0-9]{6}$");
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse("started is not enabled");
    }

    [Fact]
    public async Task Start_NeedsThePassword_AWrongOneIs400_AndNothingIsSent()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();

        using var none = await App.PostAsync(StartPath, new { }, user.AccessToken);
        using var wrong = await App.PostAsync(StartPath, new { password = "Wrong-Password-1!" }, user.AccessToken);

        (await none.ShouldBeValidationProblemAsync()).ShouldBe(["password"]);
        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-password");
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirm_WithTheTextedCode_TurnsSmsTwoFactorOn_AndReturnsTenRecoveryCodes()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();

        var (_, codes) = await EnrolSmsAsync(user);

        codes.Length.ShouldBe(10);
        codes.Distinct().Count().ShouldBe(10);
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
        var stored = await StoredUserAsync(user.UserId);
        stored.TwoFactorEnabled.ShouldBeTrue();
        stored.TwoFactorMethod.ShouldBe(TwoFactorMethod.Sms);
        stored.PhoneNumberConfirmed.ShouldBeTrue();
        var enabled = (await App.AuditAsync("auth.2fa-enabled")).ShouldHaveSingleItem();
        enabled.ActorId.ShouldBe(user.UserId);
        JsonDocument.Parse(enabled.DetailsJson!).RootElement.GetProperty("method").GetString().ShouldBe("sms");
        codes.ShouldAllBe(code => !enabled.DetailsJson!.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Confirm_WithAWrongOrMalformedCode_Fails_AndTwoFactorStaysOff()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        var real = Sms.LastCode();
        var wrong = real == "000000" ? "111111" : "000000";

        using var wrongCode = await App.PostAsync(ConfirmPath, new { code = wrong }, user.AccessToken);
        using var malformed = await App.PostAsync(ConfirmPath, new { code = "12ab" }, user.AccessToken);

        await wrongCode.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
        (await malformed.ShouldBeValidationProblemAsync()).ShouldBe(["code"]);
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse();
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBeNull();
        (await App.AuditAsync("auth.2fa-enabled")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Enrolling_EndsEveryOtherSession_ButKeepsTheOneThatEnabledIt()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        var other = await LoginAgainAsync(user);

        await EnrolSmsAsync(user);

        using var otherMe = await App.GetAsync("/api/v1/me", other.AccessToken);
        using var thisMe = await App.GetAsync("/api/v1/me", user.AccessToken);
        otherMe.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        thisMe.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task StartAndConfirm_WhenTwoFactorIsAlreadyOn_Are409AlreadyEnabled()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();

        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        using var confirm = await App.PostAsync(ConfirmPath, new { code = "123456" }, user.AccessToken);
        using var authenticatorStart = await App.PostAsync("/api/v1/me/2fa/start", new { password = user.Password }, user.AccessToken);

        Code(await start.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).ShouldBe("two-factor-already-enabled");
        Code(await confirm.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).ShouldBe("two-factor-already-enabled");
        Code(await authenticatorStart.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).ShouldBe("two-factor-already-enabled");
    }

    [Fact]
    public async Task AnAccountWithoutAPhoneNumber_Is409PhoneNumberMissing_AndNothingIsSent()
    {
        await StartSmsAsync();
        var plain = await App.CreateUserAsync(); // created through Identity: no phone
        var session = await App.LoginAsync(plain);

        using var response = await App.PostAsync(StartPath, new { password = plain.Password }, session.AccessToken);

        Code(await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).ShouldBe("phone-number-missing");
        Sms.Sent.ShouldBeEmpty();
        (await App.AuditAsync("auth.2fa-sms-sent")).ShouldBeEmpty("nothing was sent, so nothing is audited as sent");
    }

    // ---------------------------------------------------------------- signing in

    [Fact]
    public async Task AnSmsUser_SignsInWithTheTextedCode()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);

        using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });
        var code = Sms.LastCode();
        using var login = await LoginTwoFactorAsync(challenge, code);

        send.StatusCode.ShouldBe(HttpStatusCode.OK, await send.Content.ReadAsStringAsync(Token));
        var sent = await TestApp.JsonAsync(send);
        sent.GetProperty("phoneHint").GetString().ShouldBe("+**********67");
        sent.GetProperty("resendAfterSeconds").GetInt32().ShouldBe(30);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        TestApp.RefreshCookieOf(login).ShouldNotBeNull();
        (await TestApp.JsonAsync(login)).GetProperty("user").GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
        JsonDocument.Parse((await App.AuditAsync("auth.login")).Last().DetailsJson!).RootElement.GetProperty("method").GetString().ShouldBe("sms");
    }

    [Fact]
    public async Task AWrongSmsCode_Is401_AndSignsNobodyIn()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var real = await SendSignInCodeAsync(challenge);

        using var response = await LoginTwoFactorAsync(challenge, real == "000000" ? "111111" : "000000");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
    }

    [Fact]
    public async Task AUsedSmsCode_CannotBeReplayed_OnAnotherChallenge()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var first = await ChallengeAsync(user);
        var code = await SendSignInCodeAsync(first);
        using var accepted = await LoginTwoFactorAsync(first, code);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await ChallengeAsync(user);

        using var replay = await LoginTwoFactorAsync(second, code);

        await replay.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(replay).ShouldBeNull();
    }

    [Fact]
    public async Task TheEnrolmentCode_IsNotAValidSignInCode()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        var enrolmentCode = Sms.LastCode();
        using var confirm = await App.PostAsync(ConfirmPath, new { code = enrolmentCode }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);
        var challenge = await ChallengeAsync(user);
        await SendSignInCodeAsync(challenge);

        using var response = await LoginTwoFactorAsync(challenge, enrolmentCode);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
    }

    [Fact]
    public async Task ARecoveryCode_SignsAnSmsUserIn_Once_WithoutAnyText()
    {
        await StartSmsAsync();
        var (user, recovery) = await EnrolSmsAsync();
        var sentBefore = Sms.Sent.Count;
        var first = await ChallengeAsync(user);
        var second = await ChallengeAsync(user);

        using var accepted = await LoginTwoFactorAsync(first, recovery[0]);
        using var reuse = await LoginTwoFactorAsync(second, recovery[0]);

        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Token));
        await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        Sms.Sent.Count.ShouldBe(sentBefore, "a recovery code needs no text message");
        JsonDocument.Parse((await App.AuditAsync("auth.login")).Last().DetailsJson!).RootElement.GetProperty("method").GetString().ShouldBe("recovery-code");
    }

    [Fact]
    public async Task AnAuthenticatorCode_IsRejected_ForAnSmsUser_EvenWithAnAuthenticatorKeyOnTheAccount()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        // The authenticator set-up was started (a key exists) but never confirmed; the user then chose SMS.
        using var authenticatorStart = await App.PostAsync("/api/v1/me/2fa/start", new { password = user.Password }, user.AccessToken);
        var key = (await TestApp.JsonAsync(authenticatorStart)).GetProperty("sharedKey").GetString()!;
        await EnrolSmsAsync(user);
        var challenge = await ChallengeAsync(user);
        await SendSignInCodeAsync(challenge);

        using var response = await LoginTwoFactorAsync(challenge, Totp.Code(key));

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
    }

    [Fact]
    public async Task AnSmsCode_IsRejected_ForAnAuthenticatorUser_AndSendingIsInvalidChallenge()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync("/api/v1/me/2fa/start", new { password = user.Password }, user.AccessToken);
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;
        using var confirm = await App.PostAsync("/api/v1/me/2fa/confirm", new { code = Totp.Code(key) }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);
        var challenge = await ChallengeAsync(user);

        using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });
        using var login = await LoginTwoFactorAsync(challenge, "123456");

        await send.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        await login.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        Sms.Sent.ShouldBeEmpty();
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBe(TwoFactorMethod.Authenticator);
    }

    [Fact]
    public async Task TheAuthenticatorFlow_StillWorksEndToEnd_WhileTheSwitchIsOn()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync("/api/v1/me/2fa/start", new { password = user.Password }, user.AccessToken);
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;
        using var confirm = await App.PostAsync("/api/v1/me/2fa/confirm", new { code = Totp.Code(key) }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
        var challenge = await ChallengeAsync(user);

        using var login = await LoginTwoFactorAsync(challenge, Totp.Code(key, 1));

        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBe(TwoFactorMethod.Authenticator);
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnInvalidOrMissingChallengeToken_ForSend_Is401OrValidation()
    {
        await StartSmsAsync();

        using var forged = await App.PostAsync(SendPath, new { challengeToken = "not-a-challenge" });
        using var missing = await App.PostAsync(SendPath, new { });

        await forged.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");
        (await missing.ShouldBeValidationProblemAsync()).ShouldBe(["challengeToken"]);
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnSmsUser_CanSignInAgainRightAfterwards_WithAFreshlyTextedCode()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var first = await ChallengeAsync(user);
        using var firstLogin = await LoginTwoFactorAsync(first, await SendSignInCodeAsync(first));
        firstLogin.StatusCode.ShouldBe(HttpStatusCode.OK);

        var second = await ChallengeAsync(user);
        var code = await SendSignInCodeAsync(second);
        using var secondLogin = await LoginTwoFactorAsync(second, code);

        secondLogin.StatusCode.ShouldBe(HttpStatusCode.OK, "a user who signs in twice within a few minutes must not be locked out by the replay guard: " + await secondLogin.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- the stored code: lifetime, resends, guesses

    private const string SmsRowProvider = "[AspNetUserStore]";
    private const string SignInRow = "SmsCode.SignIn";
    private const string EnrolmentRow = "SmsCode.Enrolment";

    /// <summary>The stored SMS code rows (AspNetUserTokens) of one purpose for a user.</summary>
    private Task<List<IdentityUserToken<Guid>>> SmsRowsAsync(Guid userId, string name) =>
        WithDbAsync(db => Task.FromResult(db.Set<IdentityUserToken<Guid>>()
            .Where(t => t.UserId == userId && t.LoginProvider == SmsRowProvider && t.Name == name)
            .ToList()));

    /// <summary>A 6-digit code that is not <paramref name="real"/>.</summary>
    private static string WrongOf(string real) => real == "000000" ? "111111" : "000000";

    /// <summary>Starts SMS enrolment for a fresh account (2FA still off): the enrolment code is texted.</summary>
    private async Task<(RegisteredUser User, string Code)> StartEnrolmentAsync()
    {
        var user = await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        return (user, Sms.LastCode());
    }

    /// <summary>A password reset through the real endpoint (it changes the security stamp).</summary>
    private async Task ResetPasswordAsync(Guid userId, string newPassword)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        var token = (await resets.CreateTokenAsync(userId, Token)).ShouldNotBeNull();

        using var reset = await App.PostAsync("/api/v1/auth/password/reset", new { userId, token, newPassword });

        reset.StatusCode.ShouldBe(HttpStatusCode.NoContent, await reset.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData(299, true)]   // 4 min 59 s: still inside the five minutes
    [InlineData(301, false)]  // 5 min 1 s: expired
    public async Task ASignInCode_WorksForFiveMinutes_AndIsRefusedAfterwards(int secondsAfterSending, bool accepted)
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var code = await SendSignInCodeAsync(challenge);

        App.Clock.Advance(TimeSpan.FromSeconds(secondsAfterSending));
        using var response = await LoginTwoFactorAsync(challenge, code);

        if (accepted)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
            TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        }
        else
        {
            await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
            TestApp.RefreshCookieOf(response).ShouldBeNull();
        }
    }

    [Fact]
    public async Task AResend_OnTheSameChallenge_VoidsTheOlderCode_AndTheNewestWorks()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var older = await SendSignInCodeAsync(challenge);

        App.Clock.Advance(TimeSpan.FromSeconds(31)); // the resend interval is 30 s
        var newest = await SendSignInCodeAsync(challenge);

        using var stale = await LoginTwoFactorAsync(challenge, older);
        await stale.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        using var current = await LoginTwoFactorAsync(challenge, newest);
        current.StatusCode.ShouldBe(HttpStatusCode.OK, await current.Content.ReadAsStringAsync(Token));
        (await SmsRowsAsync(user.UserId, SignInRow)).ShouldBeEmpty("the code is single-use");
    }

    [Fact]
    public async Task FiveWrongGuesses_DiscardTheCode_LockTheAccount_AndANewCodeWorksOnceTheLockEnds()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var real = await SendSignInCodeAsync(challenge);
        var wrong = WrongOf(real);

        for (var guess = 1; guess <= 4; guess++)
        {
            using var miss = await LoginTwoFactorAsync(challenge, wrong);
            await miss.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        }

        using var fifth = await LoginTwoFactorAsync(challenge, wrong);
        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        fifth.Header("Retry-After").ShouldNotBeNull();
        (await SmsRowsAsync(user.UserId, SignInRow)).ShouldBeEmpty("the fifth wrong guess discards the code");

        using var whileLocked = await LoginTwoFactorAsync(challenge, real);
        await whileLocked.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");

        App.Clock.Advance(TimeSpan.FromSeconds(31)); // the first throttle step is 30 s
        using var discarded = await LoginTwoFactorAsync(challenge, real);
        // The discarded code is refused; that refusal is a failure too, and every failure from the fifth locks again.
        await discarded.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");

        App.Clock.Advance(TimeSpan.FromSeconds(31));
        var fresh = await SendSignInCodeAsync(challenge);
        using var login = await LoginTwoFactorAsync(challenge, fresh);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        TestApp.RefreshCookieOf(login).ShouldNotBeNull();
    }

    [Fact]
    public async Task TwoConcurrentLogins_WithTheSameTextedCode_LetExactlyOneIn_AndNeverA500()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var first = await ChallengeAsync(user);
        var second = await ChallengeAsync(user);
        var code = await SendSignInCodeAsync(first);

        var results = await Task.WhenAll(
            LoginTwoFactorAsync(first, code),
            LoginTwoFactorAsync(second, code));

        try
        {
            var statuses = string.Join(",", results.Select(r => (int)r.StatusCode));
            results.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1, statuses);
            results.Count(r => r.StatusCode == HttpStatusCode.Unauthorized).ShouldBe(1, statuses);
            results.Count(r => TestApp.RefreshCookieOf(r) is not null).ShouldBe(1);
        }
        finally
        {
            foreach (var r in results)
            {
                r.Dispose();
            }
        }
    }

    [Fact]
    public async Task ConcurrentWrongSmsCodes_NeverA500_AndEachCountsTowardTheThrottle()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var wrong = WrongOf(await SendSignInCodeAsync(challenge));
        var before = (await StoredUserAsync(user.UserId)).AccessFailedCount;

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => LoginTwoFactorAsync(challenge, wrong)));

        try
        {
            string.Join(",", results.Select(r => (int)r.StatusCode)).ShouldBe("401,401,401,401");
            (await StoredUserAsync(user.UserId)).AccessFailedCount.ShouldBe(before + 4, "each concurrent guess is a failed check");
        }
        finally
        {
            foreach (var r in results)
            {
                r.Dispose();
            }
        }
    }

    [Fact]
    public async Task DisablingTwoFactor_RemovesAPendingSignInCode()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        await SendSignInCodeAsync(challenge);
        (await SmsRowsAsync(user.UserId, SignInRow)).ShouldHaveSingleItem("a code is waiting");

        using var disable = await App.PostAsync("/api/v1/me/2fa/disable", new { password = user.Password }, user.AccessToken);

        disable.StatusCode.ShouldBe(HttpStatusCode.OK, await disable.Content.ReadAsStringAsync(Token));
        (await SmsRowsAsync(user.UserId, SignInRow)).ShouldBeEmpty();
        (await SmsRowsAsync(user.UserId, EnrolmentRow)).ShouldBeEmpty();
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBeNull();
    }

    [Fact]
    public async Task TheControl_APendingEnrolmentCode_ConfirmsWhenNothingChanged()
    {
        await StartSmsAsync();
        var (user, code) = await StartEnrolmentAsync();

        using var confirm = await App.PostAsync(ConfirmPath, new { code }, user.AccessToken);

        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AChangedPhoneNumber_VoidsAPendingEnrolmentCode()
    {
        await StartSmsAsync();
        var (user, code) = await StartEnrolmentAsync();
        using var changed = await PutAsync(ProfilePath, Profile(phone: "+358 40 123 4567"), user.AccessToken);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Token));

        using var confirm = await App.PostAsync(ConfirmPath, new { code }, user.AccessToken);

        await confirm.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
        (await StoredUserAsync(user.UserId)).TwoFactorEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task APasswordReset_ChangesTheSecurityStamp_AndVoidsAPendingEnrolmentCode()
    {
        await StartSmsAsync();
        var (user, code) = await StartEnrolmentAsync();
        var stampBefore = (await StoredUserAsync(user.UserId)).SecurityStamp;

        await ResetPasswordAsync(user.UserId, "New-Correct-Password-9!");
        (await StoredUserAsync(user.UserId)).SecurityStamp.ShouldNotBe(stampBefore, "the reset is what voids the code");
        // The old session died with the reset: sign in again (no 2FA on this account) and present the old code.
        using var relogin = await App.LoginRawAsync(user.Email, "New-Correct-Password-9!");
        relogin.StatusCode.ShouldBe(HttpStatusCode.OK, await relogin.Content.ReadAsStringAsync(Token));
        var session = (await TestApp.JsonAsync(relogin)).GetProperty("session").GetProperty("accessToken").GetString()!;

        using var confirm = await App.PostAsync(ConfirmPath, new { code }, session);

        await confirm.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
    }

    [Fact]
    public async Task APasswordReset_VoidsAPendingSignInCode()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var code = await SendSignInCodeAsync(challenge);
        var stampBefore = (await StoredUserAsync(user.UserId)).SecurityStamp;

        await ResetPasswordAsync(user.UserId, "New-Correct-Password-9!");
        (await StoredUserAsync(user.UserId)).SecurityStamp.ShouldNotBe(stampBefore);
        var next = await ChallengeAsync(user.Email, "New-Correct-Password-9!");
        using var response = await LoginTwoFactorAsync(next, code);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
    }

    [Fact]
    public async Task TheStoredCodes_AreHashed_AndNeverTheSixDigitCode()
    {
        await StartSmsAsync();
        var (user, enrolmentCode) = await StartEnrolmentAsync();
        AssertStoredHashed(await SmsRowsAsync(user.UserId, EnrolmentRow), enrolmentCode);

        using var confirm = await App.PostAsync(ConfirmPath, new { code = enrolmentCode }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
        var challenge = await ChallengeAsync(user);
        var signInCode = await SendSignInCodeAsync(challenge);

        AssertStoredHashed(await SmsRowsAsync(user.UserId, SignInRow), signInCode);
    }

    /// <summary>One row: the v1 format, five segments, and no segment (or the whole value) is the clear code.</summary>
    private static void AssertStoredHashed(List<IdentityUserToken<Guid>> rows, string code)
    {
        var row = rows.ShouldHaveSingleItem();
        row.LoginProvider.ShouldBe(SmsRowProvider);
        var value = row.Value.ShouldNotBeNull();
        value.ShouldStartWith("v1|");
        var segments = value.Split('|');
        segments.Length.ShouldBe(5);
        segments.ShouldNotContain(code);
        value.ShouldNotBe(code);
    }

    // ---------------------------------------------------------------- roles

    [Fact]
    public async Task AnAdmin_CannotStartOrConfirmSmsTwoFactor_403WithTheRoleCode()
    {
        await StartSmsAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var start = await App.PostAsync(StartPath, new { password = admin.Password }, session.AccessToken);
        using var confirm = await App.PostAsync(ConfirmPath, new { code = "123456" }, session.AccessToken);

        foreach (var response in new[] { start, confirm })
        {
            Code(await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).ShouldBe("two-factor-sms-not-allowed-for-role");
        }

        Sms.Sent.ShouldBeEmpty();
        (await StoredUserAsync(admin.Id)).TwoFactorMethod.ShouldNotBe(TwoFactorMethod.Sms);
    }

    [Fact]
    public async Task ASuperAdmin_CannotUseSmsTwoFactor_Either()
    {
        await StartSmsAsync();
        var superAdmin = await CreateSuperAdminAsync();
        var session = await App.LoginAdminAsync(superAdmin);

        using var start = await App.PostAsync(StartPath, new { password = superAdmin.Password }, session.AccessToken);

        Code(await start.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).ShouldBe("two-factor-sms-not-allowed-for-role");
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnAdminsSignInChallenge_CannotAskForAnSms_403()
    {
        await StartSmsAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync(SendPath, new { challengeToken = challenge });

        Code(await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).ShouldBe("two-factor-sms-not-allowed-for-role");
        Sms.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnSmsUser_PromotedToAdmin_MustEnrolAnAuthenticator_AndSmsStopsWorking()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        await PromoteAsync(user.UserId, Roles.Admin);

        using var login = await App.LoginRawAsync(user.Email, user.Password);

        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        json.GetProperty("session").ValueKind.ShouldBe(JsonValueKind.Null);
        TestApp.RefreshCookieOf(login).ShouldBeNull("no session until the authenticator is enrolled");
        var challenge = json.GetProperty("challenge").GetProperty("token").GetString()!;

        // The enrolment challenge cannot be traded for a text message.
        using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });
        await send.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-challenge");

        // Enrol the authenticator, and from then on the admin signs in with it.
        using var enrolStart = await App.PostAsync("/api/v1/auth/2fa/enrol/start", new { challengeToken = challenge });
        enrolStart.StatusCode.ShouldBe(HttpStatusCode.OK, await enrolStart.Content.ReadAsStringAsync(Token));
        var key = (await TestApp.JsonAsync(enrolStart)).GetProperty("sharedKey").GetString()!;
        using var enrolConfirm = await App.PostAsync("/api/v1/auth/2fa/enrol/confirm", new { challengeToken = challenge, code = Totp.Code(key) });
        enrolConfirm.StatusCode.ShouldBe(HttpStatusCode.OK, await enrolConfirm.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(user.UserId)).TwoFactorMethod.ShouldBe(TwoFactorMethod.Authenticator);

        var next = await ChallengeAsync(user);
        using var viaApp = await LoginTwoFactorAsync(next, Totp.Code(key, 1));
        viaApp.StatusCode.ShouldBe(HttpStatusCode.OK, await viaApp.Content.ReadAsStringAsync(Token));
        var sentBefore = Sms.Sent.Count;
        var third = await ChallengeAsync(user);
        using var sendAsAdmin = await App.PostAsync(SendPath, new { challengeToken = third });
        Code(await sendAsAdmin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).ShouldBe("two-factor-sms-not-allowed-for-role");
        Sms.Sent.Count.ShouldBe(sentBefore);
    }

    // ---------------------------------------------------------------- send limits

    [Fact]
    public async Task Enrolment_AllowsThreeCodes_ThirtySecondsApart_Then429SmsSendLimit_UntilTheWindowEnds()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        Task<HttpResponseMessage> Start() => App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        using var first = await Start();
        using var tooSoon = await Start();
        var problem = await tooSoon.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        Code(problem).ShouldBe("sms-send-limit");
        int.Parse(tooSoon.Header("Retry-After")!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeInRange(1, 30);
        problem.GetProperty("retryAfterSeconds").GetInt32().ShouldBeInRange(1, 30);
        Sms.Sent.Count.ShouldBe(1, "the refused request sent nothing");

        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var second = await Start();
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var third = await Start();
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var fourth = await Start();

        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        third.StatusCode.ShouldBe(HttpStatusCode.OK);
        await fourth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");
        int.Parse(fourth.Header("Retry-After")!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(30, "the cap, not the interval, is what refuses now");
        Sms.Sent.Count.ShouldBe(3);

        App.Clock.Advance(TimeSpan.FromMinutes(16));
        using var afterWindow = await Start();
        afterWindow.StatusCode.ShouldBe(HttpStatusCode.OK, "the 15-minute window is over");
        Sms.Sent.Count.ShouldBe(4);
    }

    [Fact]
    public async Task ASignInChallenge_AllowsThreeCodes_Then429SmsSendLimit()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var before = Sms.Sent.Count;
        Task<HttpResponseMessage> Send() => App.PostAsync(SendPath, new { challengeToken = challenge });

        using var first = await Send();
        using var tooSoon = await Send();
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var second = await Send();
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var third = await Send();
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var fourth = await Send();

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        await tooSoon.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        third.StatusCode.ShouldBe(HttpStatusCode.OK);
        await fourth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");
        fourth.Header("Retry-After").ShouldNotBeNull();
        (Sms.Sent.Count - before).ShouldBe(3);
        (await App.AuditAsync("auth.2fa-sms-sent")).Count(a => a.DetailsJson!.Contains("sign-in", StringComparison.Ordinal)).ShouldBe(3);
    }

    [Fact]
    public async Task AnAccount_GetsAtMostTenCodesAnHour_AcrossChallenges()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync(); // 1 text for the enrolment
        var sent = Sms.Sent.Count;
        sent.ShouldBe(1);

        // 9 more sign-in codes: three challenges with three codes each.
        for (var round = 0; round < 3; round++)
        {
            var challenge = await ChallengeAsync(user);
            for (var i = 0; i < 3; i++)
            {
                if (i > 0)
                {
                    App.Clock.Advance(TimeSpan.FromSeconds(31));
                }

                using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });
                send.StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}, code {i}: " + await send.Content.ReadAsStringAsync(Token));
            }
        }

        Sms.Sent.Count.ShouldBe(10);
        var another = await ChallengeAsync(user);

        using var eleventh = await App.PostAsync(SendPath, new { challengeToken = another });

        await eleventh.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");
        int.Parse(eleventh.Header("Retry-After")!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(60, "the hour window, not the interval");
        Sms.Sent.Count.ShouldBe(10);
    }

    [Fact]
    public async Task TheSmsRateLimitPolicy_Answers429TooManyRequests_BeforeTheUseCaseRuns()
    {
        await StartSmsAsync(extra: new Dictionary<string, string?> { ["RateLimits:Sms:PermitLimit"] = "1" });
        var user = await RegisterAsync();

        using var first = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        using var second = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        await second.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        Sms.Sent.Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- lockout

    [Fact]
    public async Task ALockedOutSmsUser_Gets429LockedOut_OnSend_AndNoText()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var challenge = await ChallengeAsync(user);
        var real = await SendSignInCodeAsync(challenge);
        var wrong = real == "000000" ? "111111" : "000000";
        var sentBefore = Sms.Sent.Count;

        HttpResponseMessage? last = null;
        for (var attempt = 0; attempt < 12 && last?.StatusCode != HttpStatusCode.TooManyRequests; attempt++)
        {
            last?.Dispose();
            last = await LoginTwoFactorAsync(challenge, wrong);
        }

        await last!.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        last!.Dispose();
        using var send = await App.PostAsync(SendPath, new { challengeToken = challenge });

        await send.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        send.Header("Retry-After").ShouldNotBeNull();
        Sms.Sent.Count.ShouldBe(sentBefore, "no text goes to a locked-out account");
    }

    [Fact]
    public async Task WrongEnrolmentCodes_CountTowardTheThrottle_UntilLockedOut()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        var real = Sms.LastCode();
        var wrong = real == "000000" ? "111111" : "000000";

        HttpResponseMessage? last = null;
        for (var attempt = 0; attempt < 12 && last?.StatusCode != HttpStatusCode.TooManyRequests; attempt++)
        {
            last?.Dispose();
            last = await App.PostAsync(ConfirmPath, new { code = wrong }, user.AccessToken);
        }

        await last!.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        last!.Header("Retry-After").ShouldNotBeNull();
        last!.Dispose();
        using var rightButLocked = await App.PostAsync(ConfirmPath, new { code = real }, user.AccessToken);
        await rightButLocked.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        (await StoredUserAsync(user.UserId)).TwoFactorEnabled.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the phone number

    [Fact]
    public async Task WhileSmsTwoFactorIsOn_ChangingThePhone_Is409_ButOtherFieldsAndTheSameNumberAreFine()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();

        using var changed = await PutAsync(ProfilePath, Profile(phone: "+358 40 123 4567"), user.AccessToken);
        using var sameNumber = await PutAsync(ProfilePath, Profile(phone: "+359 88 123 4567", city: "Plovdiv"), user.AccessToken);

        Code(await changed.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).ShouldBe("phone-used-for-two-factor");
        sameNumber.StatusCode.ShouldBe(HttpStatusCode.OK, await sameNumber.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(sameNumber);
        json.GetProperty("phone").GetString().ShouldBe("+359881234567");
        json.GetProperty("city").GetString().ShouldBe("Plovdiv");
        (await StoredUserAsync(user.UserId)).PhoneNumber.ShouldBe("+359881234567");
    }

    [Fact]
    public async Task AfterTurningSmsTwoFactorOff_ThePhoneCanBeChangedAgain()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        using var disable = await App.PostAsync("/api/v1/me/2fa/disable", new { password = user.Password }, user.AccessToken);
        disable.StatusCode.ShouldBe(HttpStatusCode.OK, await disable.Content.ReadAsStringAsync(Token));

        using var changed = await PutAsync(ProfilePath, Profile(phone: "+358 40 123 4567"), user.AccessToken);

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Token));
        var stored = await StoredUserAsync(user.UserId);
        stored.PhoneNumber.ShouldBe("+358401234567");
        stored.TwoFactorMethod.ShouldBeNull();
    }

    [Fact]
    public async Task AnAuthenticatorUser_CanStillChangeThePhone()
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync("/api/v1/me/2fa/start", new { password = user.Password }, user.AccessToken);
        var key = (await TestApp.JsonAsync(start)).GetProperty("sharedKey").GetString()!;
        using var confirm = await App.PostAsync("/api/v1/me/2fa/confirm", new { code = Totp.Code(key) }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var changed = await PutAsync(ProfilePath, Profile(phone: "+358 40 123 4567"), user.AccessToken);

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task TheProfile_StillAcceptsANullCountry_AndKeepsItNull()
    {
        await StartSmsAsync(enabled: false);
        var user = await RegisterAsync();

        using var response = await PutAsync(ProfilePath, Profile(country: null), user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("countryCode").ValueKind.ShouldBe(JsonValueKind.Null);
        (await StoredUserAsync(user.UserId)).CountryCode.ShouldBeNull();
    }

    private static Dictionary<string, object?> Profile(string phone = "+359 88 123 4567", string? city = "Sofia", string? country = "BG") => new()
    {
        ["displayName"] = "Sign Up Tester",
        ["phone"] = phone,
        ["addressLine"] = null,
        ["city"] = city,
        ["postCode"] = null,
        ["countryCode"] = country,
    };

    // ---------------------------------------------------------------- audit hygiene

    [Fact]
    public async Task TheAudit_RecordsEachSend_WithThePurpose_ButNeverThePhoneOrTheCode()
    {
        await StartSmsAsync();
        var (user, _) = await EnrolSmsAsync();
        var enrolmentCode = Sms.LastCode();
        var challenge = await ChallengeAsync(user);
        var signInCode = await SendSignInCodeAsync(challenge);

        var rows = await App.AuditAsync("auth.2fa-sms-sent");

        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(r => r.ActorId == user.UserId);
        rows.Select(r => JsonDocument.Parse(r.DetailsJson!).RootElement.GetProperty("purpose").GetString()).ShouldBe(["enrolment", "sign-in"]);
        foreach (var row in rows)
        {
            var text = row.DetailsJson + row.TargetId + row.TargetType;
            text.ShouldNotContain("881234567");
            text.ShouldNotContain(enrolmentCode);
            text.ShouldNotContain(signInCode);
        }
    }

    // ---------------------------------------------------------------- localized problems

    [Theory]
    [InlineData("bg", "Поискани са твърде много кодове.", "Изчакайте малко, преди да поискате нов код.")]
    [InlineData("en", "Too many codes were requested.", "Wait a little before asking for another code.")]
    [InlineData("fi", "Koodeja on pyydetty liian monta.", "Odota hetki ennen kuin pyydät uuden koodin.")]
    public async Task TheSendLimit_IsLocalized_AndKeepsTheStableTypeAndCode(string lang, string title, string detail)
    {
        await StartSmsAsync();
        var user = await RegisterAsync();
        using var first = await App.PostAsync($"{StartPath}?lang={lang}", new { password = user.Password }, user.AccessToken);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var second = await App.PostAsync($"{StartPath}?lang={lang}", new { password = user.Password }, user.AccessToken);

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "sms-send-limit");
        second.Header("Content-Language").ShouldBe(lang);
        problem.GetProperty("title").GetString().ShouldBe(title);
        problem.GetProperty("detail").GetString().ShouldBe(detail);
        Code(problem).ShouldBe("sms-send-limit");
    }

    [Theory]
    [InlineData("bg", "Администраторските профили използват приложение за удостоверяване; SMS кодове не са налични.")]
    [InlineData("en", "Admin accounts must use an authenticator app; SMS codes are not available.")]
    [InlineData("fi", "Ylläpitäjätilit käyttävät todennussovellusta; tekstiviestikoodit eivät ole käytettävissä.")]
    public async Task TheAdminRefusal_IsLocalized_AndKeepsTheStableCode(string lang, string detail)
    {
        await StartSmsAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await App.PostAsync($"{StartPath}?lang={lang}", new { password = admin.Password }, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        response.Header("Content-Language").ShouldBe(lang);
        problem.GetProperty("detail").GetString().ShouldBe(detail);
        Code(problem).ShouldBe("two-factor-sms-not-allowed-for-role");
    }

    [Fact]
    public async Task TheTextMessage_IsInTheAccountsLanguage()
    {
        await StartSmsAsync();
        var finnish = await RegisterAsync(language: "fi");
        var bulgarian = await RegisterAsync(language: "bg");

        using var fi = await App.PostAsync(StartPath, new { password = finnish.Password }, finnish.AccessToken);
        var fiText = Sms.Sent.Last().Message;
        using var bg = await App.PostAsync(StartPath, new { password = bulgarian.Password }, bulgarian.AccessToken);
        var bgText = Sms.Sent.Last().Message;

        fiText.ShouldContain("FridgeFork-koodisi");
        bgText.ShouldContain("Вашият код за FridgeFork");
    }
}
