using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// Concurrent failed passwords against the progressive throttle over the real API and SQL Server: every failure is counted
/// once (exactly the policy's number), a burst answers only 401 or the lockout answer, an expired window restarts at one, and
/// a password reset racing failed sign-ins is never a 500 and leaves the throttle cleared unless a failure came after it.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ConcurrentPasswordThrottleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Wrong = "Wrong-Password-1!";
    private const string ResetPath = "/api/v1/auth/password/reset";
    private const string NewPassword = "New-Correct-Password-9!";
    private const int Rounds = 10;

    private AuthSettings Settings => App.Factory.Services.GetRequiredService<AuthSettings>();

    private async Task<ApplicationUser> StoredAsync(Guid id)
    {
        await using var db = Database.CreateDbContext();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, TestContext.Current.CancellationToken);
    }

    private async Task<int> LockoutAuditsOfAsync(Guid userId) =>
        (await App.AuditAsync("auth.lockout")).Count(row => row.ActorId == userId);

    private async Task<string> ResetTokenAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        return (await resets.CreateTokenAsync(userId, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    // ---------------------------------------------------------------- concurrent wrong passwords

    [Theory]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(20)]
    public async Task ConcurrentWrongPasswords_FromZero_AreCountedByThePolicy_AndLockOnce(int attempts)
    {
        await StartAsync();
        var expected = ConcurrentAttempts.Expect(attempts, App.Factory.Services.GetRequiredService<AuthSettings>());

        for (var round = 0; round < Rounds; round++)
        {
            var user = await App.CreateUserAsync();
            (await StoredAsync(user.Id)).AccessFailedCount.ShouldBe(0, $"round {round}: a new account starts clean");

            var before = App.Clock.GetUtcNow();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(attempts, _ => App.LoginRawAsync(user.Email, Wrong));
            var after = App.Clock.GetUtcNow();
            try
            {
                await ConcurrentAttempts.AssertBurstOutcomesAsync(responses, expected, "invalid-credentials");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ConcurrentAttempts.AssertStoredThrottle(await StoredAsync(user.Id), expected, before, after);
            (await LockoutAuditsOfAsync(user.Id)).ShouldBe(expected.Locks ? 1 : 0, $"round {round}: one lockout audit when the burst locks");
        }
    }

    // ---------------------------------------------------------------- an expired window

    [Fact]
    public async Task AWindowThatExpired_WithThreeConcurrentFailures_RestartsAtThree_WithoutALock()
    {
        await StartAsync();
        var expected = ConcurrentAttempts.Expect(3, Settings);
        expected.Locks.ShouldBeFalse("three failures are free");

        for (var round = 0; round < Rounds; round++)
        {
            var user = await App.CreateUserAsync();
            // Seven failures in a window that opened 25 hours ago: the window has expired, so the next failure starts afresh.
            await using (var db = Database.CreateDbContext())
            {
                var row = await db.Users.SingleAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
                row.AccessFailedCount = 7;
                row.FailedLoginWindowStartedAt = App.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(25);
                row.LockoutEnd = null;
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            var before = App.Clock.GetUtcNow();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(3, _ => App.LoginRawAsync(user.Email, Wrong));
            var after = App.Clock.GetUtcNow();
            try
            {
                await ConcurrentAttempts.AssertBurstOutcomesAsync(responses, expected, "invalid-credentials");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            ConcurrentAttempts.AssertStoredThrottle(await StoredAsync(user.Id), expected, before, after);
        }
    }

    // ---------------------------------------------------------------- a reset racing failed sign-ins

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    public async Task APasswordReset_WithAValidLink_RacingFailedSignIns_IsAlways204_AndTheThrottleIsClearedUnlessAFailureCameAfter(int wrongSignIns)
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["App:PublicWebBaseUrl"] = "https://fridgefork.test" });

        for (var round = 0; round < Rounds; round++)
        {
            var user = await App.CreateUserAsync();
            for (var earlier = 0; earlier < 3; earlier++)
            {
                using var failed = await App.LoginRawAsync(user.Email, Wrong);
                await failed.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
            }

            var token = await ResetTokenAsync(user.Id);
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                wrongSignIns + 1,
                index => index == 0
                    ? App.PostAsync(ResetPath, new { userId = user.Id, token, newPassword = NewPassword })
                    : App.LoginRawAsync(user.Email, Wrong));
            try
            {
                responses[0].StatusCode.ShouldBe(HttpStatusCode.NoContent, $"round {round}: a valid link is never refused by a racing failed sign-in");

                foreach (var response in responses.Skip(1))
                {
                    (await ConcurrentAttempts.ReadOutcomeAsync(response, "invalid-credentials")).ShouldNotBe(HttpStatusCode.OK, "the wrong password never signs in");
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            // Failures that committed before the reset's clear are wiped; one that committed after it stays counted.
            var stored = await StoredAsync(user.Id);
            if (stored.AccessFailedCount == 0)
            {
                stored.FailedLoginWindowStartedAt.ShouldBeNull($"round {round}: a zero count closes the window");
                stored.LockoutEnd.ShouldBeNull($"round {round}: a zero count has no lock");
            }
            else
            {
                stored.FailedLoginWindowStartedAt.ShouldNotBeNull($"round {round}: failures after the reset opened a window");
                (stored.AccessFailedCount <= wrongSignIns).ShouldBeTrue($"round {round}: the count never exceeds the failed sign-ins sent");
            }
        }
    }

    [Fact]
    public async Task TwoConcurrentResets_WithOneLink_LetExactlyOneIn()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["App:PublicWebBaseUrl"] = "https://fridgefork.test" });

        for (var round = 0; round < Rounds; round++)
        {
            var user = await App.CreateUserAsync();
            var token = await ResetTokenAsync(user.Id);

            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
                2,
                _ => App.PostAsync(ResetPath, new { userId = user.Id, token, newPassword = NewPassword }));
            try
            {
                var statuses = responses.Select(r => r.StatusCode).ToList();
                statuses.Count(s => s == HttpStatusCode.NoContent).ShouldBe(1, $"round {round}: one reset wins");
                var loser = responses.Single(r => r.StatusCode != HttpStatusCode.NoContent);
                await loser.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var stored = await StoredAsync(user.Id);
            stored.AccessFailedCount.ShouldBe(0);
            stored.FailedLoginWindowStartedAt.ShouldBeNull();
            stored.LockoutEnd.ShouldBeNull();
        }
    }

    [Fact]
    public async Task APasswordReset_AfterConcurrentFailures_ClearsEveryThrottleField_Exactly()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["App:PublicWebBaseUrl"] = "https://fridgefork.test" });

        for (var round = 0; round < Rounds; round++)
        {
            var user = await App.CreateUserAsync();
            var responses = await ConcurrentAttempts.ReleaseTogetherAsync(8, _ => App.LoginRawAsync(user.Email, Wrong));
            foreach (var response in responses)
            {
                response.Dispose();
            }

            // All the failures have finished before the reset starts, so the reset is the last writer: every field is cleared.
            (await StoredAsync(user.Id)).AccessFailedCount.ShouldBeGreaterThan(0, $"round {round}: the failures counted");
            var token = await ResetTokenAsync(user.Id);
            using var reset = await App.PostAsync(ResetPath, new { userId = user.Id, token, newPassword = NewPassword });
            reset.StatusCode.ShouldBe(HttpStatusCode.NoContent);

            var stored = await StoredAsync(user.Id);
            stored.AccessFailedCount.ShouldBe(0);
            stored.FailedLoginWindowStartedAt.ShouldBeNull();
            stored.LockoutEnd.ShouldBeNull();
        }
    }
}
