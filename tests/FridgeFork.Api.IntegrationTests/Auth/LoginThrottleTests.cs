using System.Globalization;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// Progressive sign-in throttling over the real API and SQL Server: failures 1-4 are free, failures 5-9 lock for 30 s each,
/// 10-14 for 1 min, 15-19 for 2 min, 20-24 for 4 min (doubling every 5, capped at 24 h). The window opens at the first failure
/// and lasts 24 h; a complete sign-in or a password reset resets it; locked attempts are answered 429 and not counted.
/// Lockout is judged on the injected clock, so <c>App.Clock.Advance</c> plays the waiting.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class LoginThrottleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Wrong = "Wrong-Password-1!";
    private const string TwoFactorPath = "/api/v1/auth/login/2fa";
    private const string ForgotPath = "/api/v1/auth/password/forgot";
    private const string ResetPath = "/api/v1/auth/password/reset";
    private const string NewPassword = "New-Correct-Password-9!";

    private static readonly Dictionary<string, string?> WithMail = new() { ["App:PublicWebBaseUrl"] = "https://fridgefork.test" };

    /// <summary>The documented delay in seconds after the n-th failure of a window (independent of the production code).</summary>
    private static int ExpectedDelaySeconds(int failures)
    {
        if (failures < 5)
        {
            return 0;
        }

        return (int)Math.Min(30d * Math.Pow(2, (failures - 5) / 5), 24 * 3600);
    }

    private static int RetryAfterOf(HttpResponseMessage response) =>
        int.Parse(response.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture);

    private async Task<HttpResponseMessage> FailAsync(TestUser user) => await App.LoginRawAsync(user.Email, Wrong);

    private async Task<ApplicationUser> StoredAsync(Guid id)
    {
        await using var db = Database.CreateDbContext();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, TestContext.Current.CancellationToken);
    }

    private async Task UpdateStoredAsync(Guid id, Action<ApplicationUser> change)
    {
        await using var db = Database.CreateDbContext();
        var user = await db.Users.SingleAsync(u => u.Id == id, TestContext.Current.CancellationToken);
        change(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> ResetTokenAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        return (await resets.CreateTokenAsync(userId, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    /// <summary>Fails the password <paramref name="count"/> times, waiting out each throttle in between, and returns the last answer.</summary>
    private async Task<HttpResponseMessage> FailTimesAsync(TestUser user, int count)
    {
        HttpResponseMessage? last = null;
        for (var n = 1; n <= count; n++)
        {
            last?.Dispose();
            last = await FailAsync(user);
            if (n < count && ExpectedDelaySeconds(n) > 0)
            {
                App.Clock.Advance(TimeSpan.FromSeconds(ExpectedDelaySeconds(n) + 1));
            }
        }

        return last.ShouldNotBeNull();
    }

    // ---------------------------------------------------------------- the ladder

    [Fact]
    public async Task TheFifthWrongPassword_Is429LockedOut_WithRetryAfterOfAboutThirtySeconds()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var failed = await FailAsync(user);
            await failed.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
            failed.Header("Retry-After").ShouldBeNull();
        }

        using var fifth = await FailAsync(user);

        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(fifth).ShouldBeInRange(25, 30);
    }

    [Fact]
    public async Task EveryFailureFromTheFifth_LocksForTheNextStepOfTheLadder_UpToFourMinutes()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        for (var failure = 1; failure <= 25; failure++)
        {
            using var response = await FailAsync(user);
            var expected = ExpectedDelaySeconds(failure);
            if (expected == 0)
            {
                await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
                continue;
            }

            await response.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
            RetryAfterOf(response).ShouldBeInRange(expected - 2, expected, $"failure {failure}");
            App.Clock.Advance(TimeSpan.FromSeconds(expected + 1)); // wait the lock out; the next failure counts
        }

        (await StoredAsync(user.Id)).AccessFailedCount.ShouldBe(25);
    }

    [Fact]
    public async Task Failures6To9_Lock30Seconds_AndTheTenth_LocksAboutAMinute()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        for (var failure = 6; failure <= 9; failure++)
        {
            using var step = await FailAsync(user);
            await step.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
            RetryAfterOf(step).ShouldBeInRange(28, 30);
            App.Clock.Advance(TimeSpan.FromSeconds(31));
        }

        using var tenth = await FailAsync(user);

        await tenth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(tenth).ShouldBeInRange(58, 62);
    }

    [Fact]
    public async Task TheWait_CountsDown_WithTheClock()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);

        App.Clock.Advance(TimeSpan.FromSeconds(10));
        using var during = await App.LoginRawAsync(user.Email, user.Password);

        await during.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(during).ShouldBeInRange(18, 20);
    }

    // ---------------------------------------------------------------- locked attempts

    [Fact]
    public async Task LockedAttempts_IncludingTheCorrectPassword_Are429_NoSession_AndAreNotCounted()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);
        var before = await StoredAsync(user.Id);
        before.AccessFailedCount.ShouldBe(5);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var wrong = await FailAsync(user);
            await wrong.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
            TestApp.RefreshCookieOf(wrong).ShouldBeNull();
        }

        using var correct = await App.LoginRawAsync(user.Email, user.Password);
        await correct.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        TestApp.RefreshCookieOf(correct).ShouldBeNull();

        var after = await StoredAsync(user.Id);
        after.AccessFailedCount.ShouldBe(5, "locked attempts are not counted");
        after.LockoutEnd.ShouldBe(before.LockoutEnd, "locked attempts do not extend the lock");
        after.FailedLoginWindowStartedAt.ShouldBe(before.FailedLoginWindowStartedAt);

        // Had the locked attempts counted, this would be failure 9 or later; it is failure 6 and locks for 30 s.
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var sixth = await FailAsync(user);
        RetryAfterOf(sixth).ShouldBeInRange(28, 30);
        (await StoredAsync(user.Id)).AccessFailedCount.ShouldBe(6);
    }

    [Fact]
    public async Task ALockedAccount_CanSignInAgain_WhenTheClockPassesTheLockoutEnd()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);

        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var response = await App.LoginRawAsync(user.Email, user.Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TestApp.RefreshCookieOf(response).ShouldNotBeNull();
    }

    [Fact]
    public async Task LockedAttempts_AreAudited_AsLoginFailed_AndNeverAsANewLockout()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);

        using var locked = await FailAsync(user);

        await locked.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        (await App.AuditAsync("auth.lockout")).ShouldHaveSingleItem();
        (await App.AuditAsync("auth.login-failed")).Last().DetailsJson.ShouldNotBeNull().ShouldContain("locked-out");
    }

    // ---------------------------------------------------------------- the window

    [Fact]
    public async Task FiveFailures_ThenAFullWindow_StartANewWindow_SoTheNextWrongPasswordIs401()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);

        App.Clock.Advance(TimeSpan.FromHours(24));
        using var next = await FailAsync(user);

        await next.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        var stored = await StoredAsync(user.Id);
        stored.AccessFailedCount.ShouldBe(1);
        var started = stored.FailedLoginWindowStartedAt.ShouldNotBeNull();
        new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc))
            .ShouldBe(App.Clock.GetUtcNow(), TimeSpan.FromMinutes(1), "the new window opens at this failure");
    }

    [Fact]
    public async Task TheWindow_StartsAtTheFirstFailure_AndDoesNotSlide()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var first = await FailAsync(user); // opens the window
        App.Clock.Advance(TimeSpan.FromHours(23));
        for (var failure = 2; failure <= 4; failure++)
        {
            using var inside = await FailAsync(user);
            await inside.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        }

        // 25 hours after the first failure, only 2 hours after the last: the window has expired, so the count starts again at 1.
        App.Clock.Advance(TimeSpan.FromHours(2));
        using var afterTheWindow = await FailAsync(user);

        await afterTheWindow.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        (await StoredAsync(user.Id)).AccessFailedCount.ShouldBe(1);
    }

    [Fact]
    public async Task FailuresInsideOneWindow_AddUp_EvenWhenTheyAreHoursApart()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        for (var failure = 1; failure <= 4; failure++)
        {
            using var inside = await FailAsync(user);
            await inside.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
            App.Clock.Advance(TimeSpan.FromHours(5));
        }

        using var fifth = await FailAsync(user); // 20 hours after the first

        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
    }

    // ---------------------------------------------------------------- resets

    [Fact]
    public async Task ASuccessfulLogin_AfterTheWait_ResetsTheCount_SoFourMoreWrongPasswordsAre401()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var fifth = await FailTimesAsync(user, 5);
        App.Clock.Advance(TimeSpan.FromSeconds(31));

        using var success = await App.LoginRawAsync(user.Email, user.Password);

        success.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = await StoredAsync(user.Id);
        stored.AccessFailedCount.ShouldBe(0);
        stored.FailedLoginWindowStartedAt.ShouldBeNull();
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var wrong = await FailAsync(user);
            await wrong.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        }

        using var again = await FailAsync(user);
        await again.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(again).ShouldBeInRange(25, 30);
    }

    [Fact]
    public async Task APasswordReset_ClearsTheLockoutEnd_TheCount_AndTheWindow()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        using var tenth = await FailTimesAsync(user, 10);
        await tenth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        var locked = await StoredAsync(user.Id);
        locked.LockoutEnd.ShouldNotBeNull();
        locked.AccessFailedCount.ShouldBe(10);
        locked.FailedLoginWindowStartedAt.ShouldNotBeNull();
        var token = await ResetTokenAsync(user.Id);

        using var reset = await App.PostAsync(ResetPath, new { userId = user.Id, token, newPassword = NewPassword });

        reset.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var stored = await StoredAsync(user.Id);
        stored.LockoutEnd.ShouldBeNull();
        stored.AccessFailedCount.ShouldBe(0);
        stored.FailedLoginWindowStartedAt.ShouldBeNull();
        using var login = await App.LoginRawAsync(user.Email, NewPassword);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ALockedOutUser_CanAskForAResetLink_BecauseAThrottleIsNotADisable()
    {
        await StartAsync(settings: WithMail);
        var user = await App.CreateUserAsync();
        using var tenth = await FailTimesAsync(user, 10);

        using var forgot = await App.PostAsync(ForgotPath, new { email = user.Email });

        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        App.Emails.Sent.ShouldHaveSingleItem();
    }

    // ---------------------------------------------------------------- throttle versus disable

    [Fact]
    public async Task ALongThrottle_FourMinutesOrMore_DoesNotEndAnExistingSession()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);

        using var twentieth = await FailTimesAsync(user, 20);

        await twentieth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(twentieth).ShouldBeInRange(238, 240);
        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);
        using var refreshed = await App.RefreshAsync(session.RefreshToken);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheCappedThrottle_TwentyFourHours_StillDoesNotEndASession()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        // 64 failures in the current window: the next one is the first at the cap (30 s * 2^12 is more than 24 h).
        await UpdateStoredAsync(user.Id, u =>
        {
            u.AccessFailedCount = 64;
            u.FailedLoginWindowStartedAt = App.Clock.GetUtcNow().UtcDateTime;
        });

        using var capped = await FailAsync(user);

        await capped.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(capped).ShouldBeInRange((24 * 3600) - 5, 24 * 3600);
        using var refreshed = await App.RefreshAsync(session.RefreshToken);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK, "a throttle of at most 24 h is not a disable");
    }

    [Fact]
    public async Task ALockoutEndMoreThanTwentyFourHoursAway_IsADisable_ItEndsSessions_AndBlocksForgotAndReset()
    {
        await StartAsync(settings: WithMail);
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        var token = await ResetTokenAsync(user.Id);
        await UpdateStoredAsync(user.Id, u => u.LockoutEnd = App.Clock.GetUtcNow().AddDays(365 * 100));

        using var refreshed = await App.RefreshAsync(session.RefreshToken);
        using var forgot = await App.PostAsync(ForgotPath, new { email = user.Email });
        using var reset = await App.PostAsync(ResetPath, new { userId = user.Id, token, newPassword = NewPassword });
        using var login = await App.LoginRawAsync(user.Email, user.Password);

        refreshed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted, "the answer never reveals the account state");
        App.Emails.Sent.ShouldBeEmpty("a disabled account gets no reset link");
        await reset.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await login.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        (await StoredAsync(user.Id)).LockoutEnd.ShouldNotBeNull("the reset did not lift the disable");
    }

    // ---------------------------------------------------------------- audit

    [Fact]
    public async Task EachThrottle_IsAudited_AsAuthLockout_WithTheDelayInSeconds()
    {
        await StartAsync();
        var user = await App.CreateUserAsync();

        using var tenth = await FailTimesAsync(user, 10);

        var lockouts = await App.AuditAsync("auth.lockout");
        lockouts.Count.ShouldBe(6, "failures 5 to 10 each throttle");
        lockouts.ShouldAllBe(row => row.ActorId == user.Id);
        var delays = lockouts
            .Select(row => JsonDocument.Parse(row.DetailsJson.ShouldNotBeNull()).RootElement.GetProperty("delaySeconds").GetInt32())
            .ToList();
        delays.Take(5).ShouldAllBe(seconds => seconds >= 29 && seconds <= 30);
        delays[5].ShouldBeInRange(59, 60, "the 10th failure");
        lockouts.Select(row => row.DetailsJson!).ShouldAllBe(json => !json.Contains(Wrong) && !json.Contains(user.Email));
    }

    // ---------------------------------------------------------------- the TOTP step shares the counter

    [Fact]
    public async Task ThreeWrongPasswordsAndTwoWrongCodes_LockOnTheFifthFailure()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var wrong = await FailAsync(admin);
            await wrong.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        }

        var challenge = await App.StartAdminLoginAsync(admin); // the right password does not reset an admin's count
        using var fourth = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });
        using var fifth = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });

        await fourth.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        RetryAfterOf(fifth).ShouldBeInRange(25, 30);
        (await StoredAsync(admin.Id)).AccessFailedCount.ShouldBe(5);
        (await App.AuditAsync("auth.lockout")).ShouldHaveSingleItem().ActorId.ShouldBe(admin.Id);
    }

    [Fact]
    public async Task ThreeWrongCodesAndTwoWrongPasswords_LockOnTheFifthFailure()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var wrong = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });
            await wrong.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-code");
        }

        using var fourth = await FailAsync(admin);
        using var fifth = await FailAsync(admin);

        await fourth.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
        await fifth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
    }

    [Fact]
    public async Task AnAdmin_LockedOnTheCodeStep_FinishesSigningIn_WithTheSameChallenge_AfterAShortWait()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var wrong = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.WrongCode(admin.TotpKey!) });
        }

        using var during = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });
        await during.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
        App.Clock.Advance(TimeSpan.FromSeconds(31));
        using var after = await App.PostAsync(TwoFactorPath, new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!) });

        after.StatusCode.ShouldBe(HttpStatusCode.OK);
        TestApp.RefreshCookieOf(after).ShouldNotBeNull();
        var stored = await StoredAsync(admin.Id);
        stored.AccessFailedCount.ShouldBe(0);
        stored.FailedLoginWindowStartedAt.ShouldBeNull();
    }
}
