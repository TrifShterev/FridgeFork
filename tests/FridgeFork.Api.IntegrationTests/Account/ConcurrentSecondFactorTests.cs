using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Concurrent second-factor guesses against the progressive throttle: recovery codes, authenticator codes and SMS codes
/// sent together on one challenge are each counted once, exactly as <see cref="LoginThrottlePolicy"/> says, and never answer
/// 500. A correct code racing wrong ones is never a 500, and a correct recovery or authenticator code succeeds when the
/// throttle has not locked yet. Every round uses a fresh account, from a count of zero.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ConcurrentSecondFactorTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string LoginTwoFactorPath = "/api/v1/auth/login/2fa";
    private const string SmsStartPath = "/api/v1/me/2fa/sms/start";
    private const string SmsConfirmPath = "/api/v1/me/2fa/sms/confirm";
    private const string SmsSendPath = "/api/v1/auth/login/2fa/sms/send";
    private const string AuthenticatorStartPath = "/api/v1/me/2fa/start";
    private const string AuthenticatorConfirmPath = "/api/v1/me/2fa/confirm";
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

    /// <summary>Starts and confirms the authenticator as the user (password first, then the code of the current step).</summary>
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

    /// <summary>Starts and confirms SMS two-factor (the enrolment code is the one texted by the start call).</summary>
    private async Task EnableSmsAsync(RegisteredUser user)
    {
        using var start = await App.PostAsync(SmsStartPath, new { password = user.Password }, user.AccessToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        using var confirm = await App.PostAsync(SmsConfirmPath, new { code = Sms.LastCode() }, user.AccessToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync(Token));
    }

    /// <summary>The password step of a sign-in: the challenge token (asserts <c>twoFactorRequired</c>).</summary>
    private async Task<string> ChallengeAsync(RegisteredUser user)
    {
        using var login = await App.LoginRawAsync(user.Email, user.Password);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        return json.GetProperty("challenge").GetProperty("token").GetString()!;
    }

    private static string WrongSmsCode(string real) => real == "000000" ? "111111" : "000000";

    private async Task<int> LockoutAuditsOfAsync(Guid userId) =>
        (await App.AuditAsync("auth.lockout")).Count(row => row.ActorId == userId);

    // ---------------------------------------------------------------- concurrent wrong guesses, counted by the policy

    [Theory]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(20)]
    public async Task ConcurrentWrongRecoveryCodes_FromZero_AreCountedByThePolicy_AndLockOnce(int attempts)
    {
        await StartAccountAsync();
        var expected = ConcurrentAttempts.Expect(attempts, Settings);

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (_, codes) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var wrong = ConcurrentAttempts.WrongRecoveryCode(codes);
            (await StoredUserAsync(user.UserId)).AccessFailedCount.ShouldBe(0, $"round {round}: a new account starts clean");

            var before = App.Clock.GetUtcNow();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(attempts, _ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong }));
            var after = App.Clock.GetUtcNow();
            try
            {
                await ConcurrentAttempts.AssertBurstOutcomesAsync(responses, expected, "invalid-code");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ConcurrentAttempts.AssertStoredThrottle(await StoredUserAsync(user.UserId), expected, before, after);
            (await LockoutAuditsOfAsync(user.UserId)).ShouldBe(expected.Locks ? 1 : 0, $"round {round}: one lockout audit when the burst locks");
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(20)]
    public async Task ConcurrentWrongAuthenticatorCodes_FromZero_AreCountedByThePolicy_AndLockOnce(int attempts)
    {
        await StartAccountAsync();
        var expected = ConcurrentAttempts.Expect(attempts, Settings);

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (key, _) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var wrong = Totp.WrongCode(key);
            (await StoredUserAsync(user.UserId)).AccessFailedCount.ShouldBe(0, $"round {round}: a new account starts clean");

            var before = App.Clock.GetUtcNow();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(attempts, _ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong }));
            var after = App.Clock.GetUtcNow();
            try
            {
                await ConcurrentAttempts.AssertBurstOutcomesAsync(responses, expected, "invalid-code");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ConcurrentAttempts.AssertStoredThrottle(await StoredUserAsync(user.UserId), expected, before, after);
            (await LockoutAuditsOfAsync(user.UserId)).ShouldBe(expected.Locks ? 1 : 0, $"round {round}: one lockout audit when the burst locks");
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(20)]
    public async Task ConcurrentWrongSmsCodes_FromZero_AreCountedByThePolicy_ExactlyOnAccountLevel(int attempts)
    {
        // The per-code attempt counter may lose increments under concurrency; the account-wide count must still be exact.
        await StartSmsAsync();
        var expected = ConcurrentAttempts.Expect(attempts, Settings);

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            await EnableSmsAsync(user);
            var challenge = await ChallengeAsync(user);
            using var send = await App.PostAsync(SmsSendPath, new { challengeToken = challenge });
            send.StatusCode.ShouldBe(HttpStatusCode.OK, await send.Content.ReadAsStringAsync(Token));
            var wrong = WrongSmsCode(Sms.LastCode());
            (await StoredUserAsync(user.UserId)).AccessFailedCount.ShouldBe(0, $"round {round}: a new account starts clean");

            var before = App.Clock.GetUtcNow();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(attempts, _ => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = wrong }));
            var after = App.Clock.GetUtcNow();
            try
            {
                await ConcurrentAttempts.AssertBurstOutcomesAsync(responses, expected, "invalid-code");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ConcurrentAttempts.AssertStoredThrottle(await StoredUserAsync(user.UserId), expected, before, after);
            (await LockoutAuditsOfAsync(user.UserId)).ShouldBe(expected.Locks ? 1 : 0, $"round {round}: one lockout audit when the burst locks");
        }
    }

    // ---------------------------------------------------------------- a correct code racing wrong ones

    /// <summary>
    /// One correct code (index 0) and <paramref name="wrongCount"/> wrong ones start together on one challenge. The correct
    /// code must succeed while the wrong ones stay below the first lock; with a lock possible, it is 200 or the lockout answer.
    /// </summary>
    private async Task RaceCorrectCodeAsync(int wrongCount, bool recovery)
    {
        await StartAccountAsync();
        var lockReachable = wrongCount >= ConcurrentAttempts.FirstLockingFailure(Settings);

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (key, codes) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var correct = recovery ? codes[0] : Totp.Code(key, 1); // the enrolment used the current step; the next step is fresh
            var wrong = recovery ? ConcurrentAttempts.WrongRecoveryCode(codes) : Totp.WrongCode(key);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                wrongCount + 1,
                index => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = index == 0 ? correct : wrong }));
            try
            {
                var correctOutcome = await ConcurrentAttempts.ReadOutcomeAsync(responses[0], "invalid-code");
                if (lockReachable)
                {
                    (correctOutcome is HttpStatusCode.OK or HttpStatusCode.TooManyRequests).ShouldBeTrue(
                        $"round {round}: the correct code is 200, or refused by a lock that already holds, never {(int)correctOutcome}");
                }
                else
                {
                    correctOutcome.ShouldBe(HttpStatusCode.OK, $"round {round}: the correct code succeeds below the first lock");
                }

                if (correctOutcome == HttpStatusCode.OK)
                {
                    TestApp.RefreshCookieOf(responses[0]).ShouldNotBeNull($"round {round}: a success sets the session cookie");
                }

                var wrongOutcomes = new List<HttpStatusCode>();
                foreach (var response in responses.Skip(1))
                {
                    wrongOutcomes.Add(await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-code"));
                }

                if (!lockReachable)
                {
                    wrongOutcomes.ShouldAllBe(outcome => outcome == HttpStatusCode.Unauthorized, $"round {round}: below the first lock, every wrong code is a plain 401");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var stored = await StoredUserAsync(user.UserId);
            stored.AccessFailedCount.ShouldBeInRange(0, wrongCount, $"round {round}: the count stays within what the wrong guesses could add");
            if (!lockReachable)
            {
                stored.LockoutEnd.ShouldBeNull($"round {round}: no lock below the first locking failure");
            }
        }
    }

    [Fact]
    public async Task ACorrectRecoveryCode_RacingFourWrongOnes_Succeeds_AndTheCodeIsSpent()
    {
        // The four wrong guesses can all land after the correct code has reset the count (the order is a race), leaving 4 failures;
        // the reuse check below is then the 5th, which the default policy answers with the first lock (429 locked-out), not 401.
        // This test is about the spent code, not the throttle, so the throttle gets one more free failure: 4 + 1 stays below it in
        // every order. The throttle itself is covered by the tests above and by LoginThrottle tests.
        await StartAccountAsync(new Dictionary<string, string?> { ["Auth:FreeFailedAttempts"] = "6" });
        Settings.FreeFailedAttempts.ShouldBe(6);

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (_, codes) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var correct = codes[0];
            var wrong = ConcurrentAttempts.WrongRecoveryCode(codes);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                5,
                index => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = index == 0 ? correct : wrong }));
            try
            {
                responses[0].StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}: the correct recovery code succeeds");
                TestApp.RefreshCookieOf(responses[0]).ShouldNotBeNull();
                foreach (var response in responses.Skip(1))
                {
                    (await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-code")).ShouldBe(HttpStatusCode.Unauthorized);
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var again = await ChallengeAsync(user);
            using var reuse = await App.PostAsync(LoginTwoFactorPath, new { challengeToken = again, code = correct });
            await reuse.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        }
    }

    [Fact]
    public async Task ACorrectTotpCode_RacingFourWrongOnes_Succeeds()
    {
        await StartAccountAsync();
        var expected = ConcurrentAttempts.Expect(4, Settings);
        expected.Locks.ShouldBeFalse("four wrong guesses stay below the first lock");

        for (var round = 0; round < Rounds; round++)
        {
            var user = await RegisterAsync();
            var (key, _) = await EnableAuthenticatorAsync(user);
            var challenge = await ChallengeAsync(user);
            var correct = Totp.Code(key, 1);
            var wrong = Totp.WrongCode(key);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                5,
                index => App.PostAsync(LoginTwoFactorPath, new { challengeToken = challenge, code = index == 0 ? correct : wrong }));
            try
            {
                responses[0].StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}: the correct code succeeds");
                TestApp.RefreshCookieOf(responses[0]).ShouldNotBeNull();
                foreach (var response in responses.Skip(1))
                {
                    (await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-code")).ShouldBe(HttpStatusCode.Unauthorized);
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

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    public async Task ACorrectRecoveryCode_RacingFiveToTenWrongOnes_NeverA500(int wrongCount) =>
        await RaceCorrectCodeAsync(wrongCount, recovery: true);

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    public async Task ACorrectTotpCode_RacingFiveToTenWrongOnes_NeverA500(int wrongCount) =>
        await RaceCorrectCodeAsync(wrongCount, recovery: false);
}
