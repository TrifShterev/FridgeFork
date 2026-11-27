using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Notifications;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Concurrent redemption of one-time codes: two requests with the same recovery or SMS code (one wins, the loser is refused),
/// a correct SMS code racing wrong guesses, the per-code attempts of an SMS code under a burst, e-mail confirmation racing
/// failed sign-ins, the account's own changes (confirm, disable, regenerate) racing wrong passwords, and a recovery code
/// presented while the account is locked. Every round uses a fresh account.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ConcurrentCodeRedemptionTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string LoginTwoFactorPath = "/api/v1/auth/login/2fa";
    private const string SmsStartPath = "/api/v1/me/2fa/sms/start";
    private const string SmsConfirmPath = "/api/v1/me/2fa/sms/confirm";
    private const string SmsSendPath = "/api/v1/auth/login/2fa/sms/send";
    private const string AuthenticatorStartPath = "/api/v1/me/2fa/start";
    private const string AuthenticatorConfirmPath = "/api/v1/me/2fa/confirm";
    private const string DisablePath = "/api/v1/me/2fa/disable";
    private const string RecoveryCodesPath = "/api/v1/me/2fa/recovery-codes";
    private const string SignInSmsRow = "SmsCode.SignIn";
    private const string WrongPassword = "Wrong-Password-1!";
    private const int Rounds = 10;

    private AuthSettings Settings => App.Factory.Services.GetRequiredService<AuthSettings>();

    private CapturingSmsSender Sms => App.Factory.Services.GetRequiredService<CapturingSmsSender>();

    private Task StartSmsAsync() => StartAccountAsync(
        new Dictionary<string, string?> { ["TwoFactor:Sms:Enabled"] = "true" },
        services =>
        {
            services.RemoveAll<ISmsSender>();
            services.AddSingleton<CapturingSmsSender>();
            services.AddSingleton<ISmsSender>(provider => provider.GetRequiredService<CapturingSmsSender>());
        });

    private async Task<(string Key, string[] RecoveryCodes)> EnableAuthenticatorAsync(RegisteredUser user)
    {
        using var start = await App.PostAsync(AuthenticatorStartPath, new { password = user.Password }, user.AccessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        var key = Str(await TestApp.JsonAsync(start), "sharedKey");
        using var confirm = await App.PostAsync(AuthenticatorConfirmPath, new { code = Totp.Code(key) }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
        var codes = (await TestApp.JsonAsync(confirm)).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return (key, codes);
    }

    private async Task EnableSmsAsync(RegisteredUser user)
    {
        using var start = await App.PostAsync(SmsStartPath, new { password = user.Password }, user.AccessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        using var confirm = await App.PostAsync(SmsConfirmPath, new { code = Sms.LastCode() }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
    }

    private async Task<string> ChallengeAsync(RegisteredUser user)
    {
        using var login = await App.LoginRawAsync(user.Email, user.Password);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        return json.GetProperty("challenge").GetProperty("token").GetString()!;
    }

    /// <summary>Sends a sign-in SMS on the challenge and returns the texted code.</summary>
    private async Task<string> SendSignInCodeAsync(string challenge)
    {
        using var send = await App.PostAsync(SmsSendPath, new { challengeToken = challenge });
        send.StatusCode.ShouldBe(HttpStatusCode.OK, await send.Content.ReadAsStringAsync(Token));
        return Sms.LastCode();
    }

    private static string WrongSmsCode(string real) => real == "000000" ? "111111" : "000000";

    private async Task<List<IdentityUserToken<Guid>>> SignInRowsAsync(Guid userId) =>
        await WithDbAsync(db => Task.FromResult(db.Set<IdentityUserToken<Guid>>()
            .Where(t => t.UserId == userId && t.LoginProvider == "[AspNetUserStore]" && t.Name == SignInSmsRow)
            .ToList()));

    private async Task ClearThrottleAsync(Guid userId)
    {
        await using var db = Database.CreateDbContext();
        var row = await db.Users.SingleAsync(u => u.Id == userId, Token);
        row.AccessFailedCount = 0;
        row.FailedLoginWindowStartedAt = null;
        row.LockoutEnd = null;
        await db.SaveChangesAsync(Token);
    }

    private static string Statuses(IEnumerable<HttpResponseMessage> responses) =>
        string.Join(",", responses.Select(r => (int)r.StatusCode));

    /// <summary>Exactly one 200 with a session; every other answer is 401 invalid-code.</summary>
    private static async Task AssertOneWinnerAsync(HttpResponseMessage[] responses, string round)
    {
        var winners = responses.Where(r => r.StatusCode == HttpStatusCode.OK).ToList();
        winners.Count.ShouldBe(1, $"{round}: exactly one redemption wins ({Statuses(responses)})");
        TestApp.RefreshCookieOf(winners[0]).ShouldNotBeNull($"{round}: the winner gets a session");
        foreach (var loser in responses.Where(r => r != winners[0]))
        {
            (await ConcurrentAttempts.ReadOutcomeAsync(loser, "invalid-code")).ShouldBe(HttpStatusCode.Unauthorized, round);
        }
    }

    private static void NotServerError(HttpResponseMessage response, string what) =>
        ((int)response.StatusCode < 500).ShouldBeTrue($"{what}: HTTP {(int)response.StatusCode} is a server error");

    // ---------------------------------------------------------------- 2a: two redemptions of one code

    [Fact]
    public async Task TwoConcurrentRedemptions_OfOneRecoveryCode_LetExactlyOneIn_AndTheCodeIsSpent()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (_, codes) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var correct = codes[0];

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(2, _ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = correct }));
            try
            {
                await AssertOneWinnerAsync(responses, $"recovery round {round}");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            // The loser is refused, not counted as a guess. It counts only if it arrived after the winner had already used the
            // code (then it is a replay of a used code), so the count is 0 or 1 once the winner's success has reset it.
            ((await StoredUserAsync(user.UserId)).AccessFailedCount <= 1).ShouldBeTrue($"recovery round {round}: the refused redemption is not a guess");

            var again = await ChallengeAsync(user);
            using var reuse = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = again, code = correct });
            await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        }
    }

    [Fact]
    public async Task TwoConcurrentRedemptions_OfOneSmsCode_LetExactlyOneIn_AndTheCodeIsSpent()
    {
        await StartSmsAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            await EnableSmsAsync(user);
            var first = await ChallengeAsync(user);
            var second = await ChallengeAsync(user);
            var code = await SendSignInCodeAsync(first);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(2, index => App.PostAsync(LoginTwoFactorPath, new { challengeToken = index == 0 ? first : second, code }));
            try
            {
                await AssertOneWinnerAsync(responses, $"sms round {round}");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ((await StoredUserAsync(user.UserId)).AccessFailedCount <= 1).ShouldBeTrue($"sms round {round}: the refused redemption is not a guess");
            (await SignInRowsAsync(user.UserId)).ShouldBeEmpty($"sms round {round}: the code is consumed");

            var again = await ChallengeAsync(user);
            using var reuse = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = again, code });
            await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        }
    }

    // ---------------------------------------------------------------- 2b: a correct SMS code racing four wrong ones

    [Fact]
    public async Task ACorrectSmsCode_RacingFourWrongOnes_Succeeds_EveryRound()
    {
        await StartSmsAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            await EnableSmsAsync(user);
            var challenge = await ChallengeAsync(user);
            var correct = await SendSignInCodeAsync(challenge);
            var wrong = WrongSmsCode(correct);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(5, index => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = index == 0 ? correct : wrong }));
            try
            {
                responses[0].StatusCode.ShouldBe(HttpStatusCode.OK, $"sms round {round}: the correct code succeeds beside four wrong guesses ({Statuses(responses)})");
                TestApp.RefreshCookieOf(responses[0]).ShouldNotBeNull();
                foreach (var response in responses.Skip(1))
                {
                    (await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-code")).ShouldBe(HttpStatusCode.Unauthorized, $"sms round {round}");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            (await SignInRowsAsync(user.UserId)).ShouldBeEmpty($"sms round {round}: the consumed code is gone");
        }
    }

    // ---------------------------------------------------------------- 2c: per-code attempts under a burst

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    public async Task ConcurrentWrongSmsCodes_UseExactlyTheirAttempts_AndTheCodeIsGoneAtTheMaximum(int attempts)
    {
        await StartSmsAsync();
        var maxAttempts = SmsTwoFactorPolicyMax();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            await EnableSmsAsync(user);
            var challenge = await ChallengeAsync(user);
            var real = await SendSignInCodeAsync(challenge);
            var wrong = WrongSmsCode(real);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(attempts, _ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong }));
            try
            {
                foreach (var response in responses)
                {
                    NotServerError(response, $"sms burst round {round}");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var rows = await SignInRowsAsync(user.UserId);
            if (attempts < maxAttempts)
            {
                // Every concurrent wrong guess used exactly one attempt; none was lost, none counted twice.
                var row = rows.ShouldHaveSingleItem($"sms round {round}: the code is still there below the maximum");
                row.Value!.Split('|')[2].ShouldBe(attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), $"sms round {round}: exactly {attempts} attempts used");
            }
            else
            {
                rows.ShouldBeEmpty($"sms round {round}: the code is deleted at its {maxAttempts}th wrong guess, even under a burst");
            }

            // Lift the account lock (a test setup step), then the real code is refused: it is gone.
            await ClearThrottleAsync(user.UserId);
            var later = await ChallengeAsync(user);
            using var afterwards = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = later, code = real });
            if (attempts < maxAttempts)
            {
                afterwards.StatusCode.ShouldBe(HttpStatusCode.OK, $"sms round {round}: the code still works below the maximum");
            }
            else
            {
                await afterwards.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
            }
        }
    }

    private static int SmsTwoFactorPolicyMax() => FridgeFork.Application.Users.Auth.SmsTwoFactorPolicy.MaxCodeAttempts;

    // ---------------------------------------------------------------- 2e: e-mail confirmation racing failed sign-ins

    [Fact]
    public async Task AValidConfirmationLink_RacingFailedSignIns_IsAlways204_AndNeverInvalid()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var registered = await RegisterAsync();
            var (userId, token) = ConfirmationLinkOf(registered.Email);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                8,
                index => index == 0
                    ? ConfirmAsync(userId, token)
                    : App.LoginRawAsync(registered.Email, WrongPassword));
            try
            {
                responses[0].StatusCode.ShouldBe(HttpStatusCode.NoContent, $"round {round}: a valid link is never refused by a racing failed sign-in");
                foreach (var response in responses.Skip(1))
                {
                    (await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-credentials")).ShouldNotBe(HttpStatusCode.OK);
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            (await StoredUserAsync(registered.UserId)).EmailConfirmed.ShouldBeTrue($"round {round}: the account is confirmed");
        }
    }

    [Fact]
    public async Task TwoConcurrentClicks_OnOneConfirmationLink_AreNeverInvalidToken()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var registered = await RegisterAsync();
            var (userId, token) = ConfirmationLinkOf(registered.Email);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(2, _ => ConfirmAsync(userId, token));
            try
            {
                foreach (var response in responses)
                {
                    response.StatusCode.ShouldBe(HttpStatusCode.NoContent, $"round {round}: both clicks succeed (the second as already confirmed)");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            (await App.AuditAsync("auth.email-confirmed")).Count(a => a.ActorId == registered.UserId).ShouldBe(1, $"round {round}: only one click is the confirmation");
        }
    }

    // ---------------------------------------------------------------- 2f: the account's own changes racing wrong passwords

    [Fact]
    public async Task AuthenticatorConfirm_RacingWrongPasswords_IsNeverA500()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            using var start = await App.PostAsync(AuthenticatorStartPath, new { password = user.Password }, user.AccessToken);
            var key = Str(await TestApp.JsonAsync(start), "sharedKey");

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                6,
                index => index == 0
                    ? App.PostAsync(AuthenticatorConfirmPath, new { code = Totp.Code(key) }, user.AccessToken)
                    : App.LoginRawAsync(user.Email, WrongPassword));
            try
            {
                foreach (var response in responses)
                {
                    NotServerError(response, $"confirm round {round}");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
    }

    [Fact]
    public async Task TwoFactorDisable_RacingWrongPasswords_IsNeverA500()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            await EnableAuthenticatorAsync(user);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                6,
                index => index == 0
                    ? App.PostAsync(DisablePath, new { password = user.Password }, user.AccessToken)
                    : App.LoginRawAsync(user.Email, WrongPassword));
            try
            {
                foreach (var response in responses)
                {
                    NotServerError(response, $"disable round {round}");
                }

                // Six requests at once with five wrong passwords: the lock can land before the disable reads the account, and
                // then the disable is refused as locked (429), not as a 500. Either answer is correct.
                var outcome = await ConcurrentAttempts.ReadOutcomeAsync(responses[0], "unused");
                (outcome is HttpStatusCode.OK or HttpStatusCode.TooManyRequests).ShouldBeTrue($"round {round}: disable is 200, or the lockout answer, not {(int)outcome}");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
    }

    [Fact]
    public async Task RecoveryCodeRegeneration_RacingWrongPasswords_IsNeverA500()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (key, _) = await EnableAuthenticatorAsync(user);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                6,
                index => index == 0
                    ? App.PostAsync(RecoveryCodesPath, new { code = Totp.Code(key, 1) }, user.AccessToken)
                    : App.LoginRawAsync(user.Email, WrongPassword));
            try
            {
                foreach (var response in responses)
                {
                    NotServerError(response, $"regenerate round {round}");
                }

                // As for disable: the lock may land first, and then the regeneration is refused as locked (429), never a 500.
                var outcome = await ConcurrentAttempts.ReadOutcomeAsync(responses[0], "unused");
                (outcome is HttpStatusCode.OK or HttpStatusCode.TooManyRequests).ShouldBeTrue($"round {round}: regenerate is 200, or the lockout answer, not {(int)outcome}");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
    }

    // ---------------------------------------------------------------- 2g: a recovery code while the account is locked

    [Fact]
    public async Task ARecoveryCode_WhileTheAccountIsLocked_IsTheLockoutAnswer_IsNotSpent_AndNotCounted()
    {
        await StartAccountAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (_, codes) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user); // obtained before the lock: a password sign-in is refused while locked
            var wrong = ConcurrentAttempts.WrongRecoveryCode(codes);
            for (var guess = 1; guess <= 4; guess++)
            {
                using var miss = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong });
                await miss.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
            }

            using var locking = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong });
            await locking.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
            var lockedRow = await StoredUserAsync(user.UserId);
            lockedRow.AccessFailedCount.ShouldBe(5, $"round {round}");
            lockedRow.LockoutEnd.ShouldNotBeNull();

            using var whileLocked = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = codes[0] });
            await whileLocked.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
            whileLocked.Header("Retry-After").ShouldNotBeNull();
            TestApp.RefreshCookieOf(whileLocked).ShouldBeNull();

            var afterLocked = await StoredUserAsync(user.UserId);
            afterLocked.AccessFailedCount.ShouldBe(5, $"round {round}: the locked attempt is not counted");
            afterLocked.LockoutEnd.ShouldBe(lockedRow.LockoutEnd, $"round {round}: the locked attempt does not extend the lock");

            // Lift the lock as a test setup step, not by moving the clock: an advanced mutable clock would issue the next
            // round's access token in the future (the JWT is checked against the real clock).
            await ClearThrottleAsync(user.UserId);
            using var afterWait = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = codes[0] });
            afterWait.StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}: the code was not spent while locked ({await afterWait.Content.ReadAsStringAsync(Token)})");
        }
    }
}
