using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Optional two-factor authentication for every user (<c>/me/2fa/*</c>): start with the password, confirm with a first code,
/// ten recovery codes shown once, the sign-in step that accepts a TOTP or a recovery code, turning it off, and the rule that
/// Admin and above keep it on. Enabling and disabling end the user's other sessions.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class TwoFactorTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string StartPath = "/api/v1/me/2fa/start";
    private const string ConfirmPath = "/api/v1/me/2fa/confirm";
    private const string DisablePath = "/api/v1/me/2fa/disable";
    private const string RecoveryPath = "/api/v1/me/2fa/recovery-codes";
    private const string LoginTwoFactorPath = "/api/v1/auth/login/2fa";

    [GeneratedRegex("^[A-Z0-9]{5}-[A-Z0-9]{5}$")]
    private static partial Regex RecoveryCodeShape();

    private sealed record TwoFactorOn(string Key, string[] RecoveryCodes);

    /// <summary>Start (with the password) and confirm (with the code of the current step) as <paramref name="user"/>.</summary>
    private async Task<TwoFactorOn> EnableAsync(RegisteredUser user, string accessToken)
    {
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, accessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        var key = Str(await TestApp.JsonAsync(start), "sharedKey");
        using var confirm = await App.PostAsync(ConfirmPath, new { code = Totp.Code(key) }, accessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
        var codes = (await TestApp.JsonAsync(confirm)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return new TwoFactorOn(key, codes);
    }

    private async Task<string> ChallengeAsync(RegisteredUser user)
    {
        using var login = await App.LoginRawAsync(user.Email, user.Password);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        TestApp.RefreshCookieOf(login).ShouldBeNull("no session before the second step");
        return json.GetProperty("challenge").GetProperty("token").GetString()!;
    }

    // ---------------------------------------------------------------- start

    [Fact]
    public async Task Start_NeedsThePassword_AWrongOneIs400WrongPassword_TheRightOneGivesTheKeyAndTheQrUri()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var none = await App.PostAsync(StartPath, new { }, user.AccessToken);
        using var wrong = await App.PostAsync(StartPath, new { password = "Wrong-Password-1!" }, user.AccessToken);
        using var right = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        (await none.ShouldBeValidationProblemAsync()).ShouldBe(["password"]);
        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-password");
        right.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(right);
        Str(json, "sharedKey").Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant().ShouldMatch("^[A-Z2-7]{16,}$");
        Str(json, "authenticatorUri").ShouldStartWith("otpauth://totp/");
        Str(json, "authenticatorUri").ShouldContain("digits=6");
        json.GetProperty("digits").GetInt32().ShouldBe(6);
        json.GetProperty("periodSeconds").GetInt32().ShouldBe(30);
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse("started is not enabled");
    }

    [Fact]
    public async Task StartingTwice_GivesTheSameKeyUntilConfirmed()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var first = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        using var second = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);

        Str(await TestApp.JsonAsync(second), "sharedKey").ShouldBe(Str(await TestApp.JsonAsync(first), "sharedKey"));
    }

    [Fact]
    public async Task WrongPasswordsAtStart_CountTowardTheSignInThrottle()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        HttpResponseMessage? last = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            last?.Dispose();
            last = await App.PostAsync(StartPath, new { password = "Wrong-Password-1!" }, user.AccessToken);
        }

        await last!.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        last!.Header("Retry-After").ShouldNotBeNull();
        using var login = await App.LoginRawAsync(user.Email, user.Password);
        await login.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
    }

    // ---------------------------------------------------------------- confirm

    [Fact]
    public async Task Confirm_BeforeStart_Is409NotStarted()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var response = await App.PostAsync(ConfirmPath, new { code = "123456" }, user.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("two-factor-not-started");
    }

    [Fact]
    public async Task Confirm_WithAWrongOrMalformedCode_Fails_AndTwoFactorStaysOff()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        var key = Str(await TestApp.JsonAsync(start), "sharedKey");

        using var wrong = await App.PostAsync(ConfirmPath, new { code = Totp.WrongCode(key) }, user.AccessToken);
        using var malformed = await App.PostAsync(ConfirmPath, new { code = "12ab" }, user.AccessToken);

        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
        (await malformed.ShouldBeValidationProblemAsync()).ShouldBe(["code"]);
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse();
        (await App.AuditAsync("auth.2fa-enabled")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirm_TurnsTwoFactorOn_AndReturnsTenRecoveryCodes_ShownOnce()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        var on = await EnableAsync(user, user.AccessToken);

        on.RecoveryCodes.Length.ShouldBe(10);
        on.RecoveryCodes.Distinct().Count().ShouldBe(10);
        on.RecoveryCodes.ShouldAllBe(code => RecoveryCodeShape().IsMatch(code));
        (await MeAsync(user.AccessToken)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
        var audit = (await App.AuditAsync("auth.2fa-enabled")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.UserId);
        audit.DetailsJson!.ShouldNotContain(on.Key);
        on.RecoveryCodes.ShouldAllBe(code => !audit.DetailsJson!.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRecoveryCodes_AreNotStoredInClearText()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);

        var stored = await WithDbAsync(db => Task.FromResult(db.Set<Microsoft.AspNetCore.Identity.IdentityUserToken<Guid>>().Where(t => t.UserId == user.UserId).ToList()));

        stored.ShouldContain(t => t.Name == "RecoveryCodes", "the codes are kept (so the next check is not vacuous)");
        stored.ShouldAllBe(t => !on.RecoveryCodes.Any(code => (t.Value ?? string.Empty).Contains(code, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task StartAndConfirm_WhenAlreadyOn_Are409AlreadyEnabled()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);

        using var start = await App.PostAsync(StartPath, new { password = user.Password }, user.AccessToken);
        using var confirm = await App.PostAsync(ConfirmPath, new { code = Totp.Code(on.Key, 1) }, user.AccessToken);

        (await start.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("two-factor-already-enabled");
        (await confirm.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("two-factor-already-enabled");
    }

    [Fact]
    public async Task Enabling_EndsEveryOtherSession_ButKeepsTheOneThatEnabledIt()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var other = await LoginAgainAsync(user);

        await EnableAsync(user, user.AccessToken);

        using var otherMe = await App.GetAsync("/api/v1/me", other.AccessToken);
        using var otherRefresh = await App.RefreshAsync(other.RefreshToken);
        using var thisMe = await App.GetAsync("/api/v1/me", user.AccessToken);
        using var thisRefresh = await App.RefreshAsync(user.RefreshToken);
        otherMe.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "its access token is rejected at once");
        otherRefresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        thisMe.StatusCode.ShouldBe(HttpStatusCode.OK);
        thisRefresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonDocument.Parse((await App.AuditAsync("auth.2fa-enabled")).Single().DetailsJson!).RootElement
            .GetProperty("otherSessionsEnded").GetInt32().ShouldBe(1);
    }

    // ---------------------------------------------------------------- signing in afterwards

    [Fact]
    public async Task AfterEnabling_LoginIsChallenged_AndATotpCodeSignsIn()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var challenge = await ChallengeAsync(user);

        using var response = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = Totp.Code(on.Key, 1) });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        (await TestApp.JsonAsync(response)).GetProperty("user").GetProperty("twoFactorEnabled").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARecoveryCode_SignsIn_Once()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var code = on.RecoveryCodes[0];
        var firstChallenge = await ChallengeAsync(user);
        var secondChallenge = await ChallengeAsync(user);

        using var first = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = firstChallenge, code });
        using var reuse = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = secondChallenge, code });

        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        TestApp.RefreshCookieOf(first).ShouldNotBeNull();
        await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(reuse).ShouldBeNull();
        var used = (await App.AuditAsync("auth.recovery-code-used")).ShouldHaveSingleItem();
        used.ActorId.ShouldBe(user.UserId);
        (used.DetailsJson ?? string.Empty).ShouldNotContain(code);
        (await App.AuditAsync("auth.login")).Last().DetailsJson!.ShouldContain("recovery-code");
    }

    [Fact]
    public async Task ARecoveryCode_IsAccepted_InLowerCase_WithoutTheDash()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var challenge = await ChallengeAsync(user);

        using var response = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = on.RecoveryCodes[3].ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal) });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AWrongRecoveryCode_Is401_AndSignsNobodyIn()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var challenge = await ChallengeAsync(user);
        var wrong = on.RecoveryCodes.Contains("AAAAA-AAAAA") ? "BBBBB-BBBBB" : "AAAAA-AAAAA";

        using var response = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
    }

    // ---------------------------------------------------------------- disabling

    [Fact]
    public async Task Disable_WithThePassword_TurnsItOff_EndsOtherSessions_AndLoginIsPlainAgain()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var challenge = await ChallengeAsync(user);
        using var secondSession = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = Totp.Code(on.Key, 1) });
        var other = (await TestApp.JsonAsync(secondSession)).GetProperty("accessToken").GetString()!;

        using var response = await App.PostAsync(DisablePath, new { password = user.Password }, user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse();
        using var otherMe = await App.GetAsync("/api/v1/me", other);
        otherMe.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "the other session ended");
        (await LoginAgainAsync(user)).AccessToken.ShouldNotBeNullOrWhiteSpace();
        var audit = (await App.AuditAsync("auth.2fa-disabled")).ShouldHaveSingleItem();
        JsonDocument.Parse(audit.DetailsJson!).RootElement.GetProperty("method").GetString().ShouldBe("password");
    }

    [Fact]
    public async Task Disable_WithATotpCode_OrARecoveryCode_Works()
    {
        await StartAccountAsync();
        var byTotp = await RegisterAsync();
        var totpOn = await EnableAsync(byTotp, byTotp.AccessToken);
        var byRecovery = await RegisterAsync();
        var recoveryOn = await EnableAsync(byRecovery, byRecovery.AccessToken);

        using var withCode = await App.PostAsync(DisablePath, new { code = Totp.Code(totpOn.Key, 1) }, byTotp.AccessToken);
        using var withRecovery = await App.PostAsync(DisablePath, new { code = recoveryOn.RecoveryCodes[0] }, byRecovery.AccessToken);

        withCode.StatusCode.ShouldBe(HttpStatusCode.OK, await withCode.Content.ReadAsStringAsync(Token));
        withRecovery.StatusCode.ShouldBe(HttpStatusCode.OK, await withRecovery.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(byTotp.UserId)).TwoFactorEnabled.ShouldBeFalse();
        (await StoredUserAsync(byRecovery.UserId)).TwoFactorEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task Disable_NeedsExactlyOneProof_AndAWrongOneIs400()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);

        using var both = await App.PostAsync(DisablePath, new { code = Totp.Code(on.Key, 1), password = user.Password }, user.AccessToken);
        using var neither = await App.PostAsync(DisablePath, new { }, user.AccessToken);
        using var wrongPassword = await App.PostAsync(DisablePath, new { password = "Wrong-Password-1!" }, user.AccessToken);
        using var wrongCode = await App.PostAsync(DisablePath, new { code = Totp.WrongCode(on.Key) }, user.AccessToken);

        (await both.ShouldBeValidationProblemAsync()).ShouldBe(["code"]);
        (await neither.ShouldBeValidationProblemAsync()).ShouldBe(["code"]);
        await wrongPassword.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-password");
        await wrongCode.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
        (await StoredUserAsync(user.UserId)).TwoFactorEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task Disable_WhenOff_Is409NotEnabled()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var response = await App.PostAsync(DisablePath, new { password = user.Password }, user.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("two-factor-not-enabled");
    }

    [Fact]
    public async Task AnAdmin_CannotTurnTwoFactorOff_403RequiredForRole_WithEitherProof()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var byPassword = await App.PostAsync(DisablePath, new { password = admin.Password }, session.AccessToken);
        using var byCode = await App.PostAsync(DisablePath, new { code = Totp.Code(admin.TotpKey!, 1) }, session.AccessToken);

        foreach (var response in new[] { byPassword, byCode })
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
            problem.GetProperty("code").GetString().ShouldBe("two-factor-required-for-role");
        }

        (await StoredUserAsync(admin.Id)).TwoFactorEnabled.ShouldBeTrue();
        (await App.AuditAsync("auth.2fa-disabled")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ASuperAdmin_CannotTurnTwoFactorOff_Either()
    {
        await StartAccountAsync();
        var superAdmin = await CreateSuperAdminAsync();
        var session = await App.LoginAdminAsync(superAdmin);

        using var response = await App.PostAsync(DisablePath, new { password = superAdmin.Password }, session.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe("two-factor-required-for-role");
    }

    // ---------------------------------------------------------------- recovery codes

    [Fact]
    public async Task NewRecoveryCodes_ReplaceTheOldOnes()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);

        using var wrong = await App.PostAsync(RecoveryPath, new { code = Totp.WrongCode(on.Key) }, user.AccessToken);
        using var fresh = await App.PostAsync(RecoveryPath, new { code = Totp.Code(on.Key, 1) }, user.AccessToken);

        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-code");
        fresh.StatusCode.ShouldBe(HttpStatusCode.OK, await fresh.Content.ReadAsStringAsync(Token));
        var newCodes = (await TestApp.JsonAsync(fresh)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        newCodes.Length.ShouldBe(10);
        newCodes.Intersect(on.RecoveryCodes).ShouldBeEmpty();
        var oldChallenge = await ChallengeAsync(user);
        var newChallenge = await ChallengeAsync(user);
        using var oldCode = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = oldChallenge, code = on.RecoveryCodes[0] });
        using var newCode = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = newChallenge, code = newCodes[0] });
        await oldCode.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        newCode.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await App.AuditAsync("auth.recovery-codes-generated")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task NewRecoveryCodes_NeedTwoFactorOn()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var response = await App.PostAsync(RecoveryPath, new { code = "123456" }, user.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("two-factor-not-enabled");
    }

    [Fact]
    public async Task AnAdmin_CanGetNewRecoveryCodes()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await App.PostAsync(RecoveryPath, new { code = Totp.Code(admin.TotpKey!, 1) }, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("recoveryCodes").GetArrayLength().ShouldBe(10);
    }

    // ---------------------------------------------------------------- recovery codes at rest and under concurrency

    private Task<List<Microsoft.AspNetCore.Identity.IdentityUserToken<Guid>>> TokensOfAsync(Guid userId) =>
        WithDbAsync(db => Task.FromResult(db.Set<Microsoft.AspNetCore.Identity.IdentityUserToken<Guid>>().Where(t => t.UserId == userId && t.Name == "RecoveryCodes").ToList()));

    [Fact]
    public async Task TheStoredRecoveryCodes_AreSha256Hashes_OneEntryPerCode()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);

        var token = (await TokensOfAsync(user.UserId)).ShouldHaveSingleItem();

        var entries = token.Value!.Split(';');
        entries.Length.ShouldBe(10);
        entries.ShouldAllBe(entry => entry.Length == 64 && entry.All(c => char.IsAsciiHexDigitLower(c)));
        on.RecoveryCodes.ShouldAllBe(code => !token.Value!.Contains(code, StringComparison.OrdinalIgnoreCase) && !token.Value!.Contains(code.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AClearTextRowFromBeforeHashing_NoLongerRedeems()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        await EnableAsync(user, user.AccessToken);
        // The row as the old Identity store wrote it: LoginProvider "[AspNetUserStore]", Name "RecoveryCodes", clear text.
        await WithDbAsync(async db =>
        {
            var row = db.Set<Microsoft.AspNetCore.Identity.IdentityUserToken<Guid>>()
                .Single(t => t.UserId == user.UserId && t.LoginProvider == "[AspNetUserStore]" && t.Name == "RecoveryCodes");
            row.Value = "ABCDE-FGHIJ;KLMNO-PQRST";
            await db.SaveChangesAsync(Token);
            return 0;
        });
        var challenge = await ChallengeAsync(user);

        using var response = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = "ABCDE-FGHIJ" });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        TestApp.RefreshCookieOf(response).ShouldBeNull("a clear-text row is not a valid recovery code any more");
    }

    [Fact]
    public async Task TwoConcurrentRedeemsOfTheSameCode_LetExactlyOneIn()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var first = await ChallengeAsync(user);
        var second = await ChallengeAsync(user);
        var code = on.RecoveryCodes[0];

        var results = await Task.WhenAll(
            App.PostAsync(LoginTwoFactorPath, new { challengeToken = first, code }),
            App.PostAsync(LoginTwoFactorPath, new { challengeToken = second, code }));

        try
        {
            results.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1, string.Join(",", results.Select(r => (int)r.StatusCode)));
            results.Count(r => r.StatusCode == HttpStatusCode.Unauthorized).ShouldBe(1);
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
    public async Task ConcurrentWrongRecoveryCodes_NeverA500_AndEachCountsTowardTheThrottle()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        var challenge = await ChallengeAsync(user);
        var wrong = on.RecoveryCodes.Contains("AAAAA-AAAAA") ? "BBBBB-BBBBB" : "AAAAA-AAAAA";
        var before = (await StoredUserAsync(user.UserId)).AccessFailedCount;

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong })));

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
    public async Task RedeemingTheLastCode_LeavesAnEmptyRow_AndTotpLoginStillWorks()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();
        var on = await EnableAsync(user, user.AccessToken);
        foreach (var code in on.RecoveryCodes)
        {
            var challenge = await ChallengeAsync(user);
            using var response = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code });
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        }

        (await TokensOfAsync(user.UserId)).ShouldHaveSingleItem().Value.ShouldBeNullOrEmpty();
        var again = await ChallengeAsync(user);
        using var totp = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = again, code = Totp.Code(on.Key, 1) });
        totp.StatusCode.ShouldBe(HttpStatusCode.OK, await totp.Content.ReadAsStringAsync(Token));
        var spent = await ChallengeAsync(user);
        using var reuse = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = spent, code = on.RecoveryCodes[0] });
        await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
    }
}
