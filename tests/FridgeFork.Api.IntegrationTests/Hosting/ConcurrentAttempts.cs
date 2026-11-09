using System.Globalization;
using System.Net;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// What a burst of concurrent failed checks must leave behind on one account. Derived from <see cref="LoginThrottlePolicy"/>
/// and the account's real <see cref="AuthSettings"/>, never from literal numbers in the tests.
/// </summary>
/// <param name="Attempts">Requests sent together.</param>
/// <param name="Counted">Failures the account must count: up to and including the first locking failure.</param>
/// <param name="Unauthorized">Requests answered 401 (the free failures before the lock).</param>
/// <param name="LockedOut">Requests answered 429 <c>locked-out</c> (the locking failure and every attempt after it).</param>
/// <param name="Locks">Whether the burst reaches the first locking failure.</param>
/// <param name="LockFor">The delay the first lock gets (<see cref="LoginThrottlePolicy.DelayAfter"/> at the locking failure).</param>
public sealed record BurstExpectation(int Attempts, int Counted, int Unauthorized, int LockedOut, bool Locks, TimeSpan LockFor);

/// <summary>
/// Helpers for concurrency tests of the sign-in throttle: requests that start together behind one gate (so they really
/// overlap, with no sleeps), the policy's numbers, and the outcome checks (401 or the lockout answer, never a 500).
/// </summary>
public static class ConcurrentAttempts
{
    /// <summary>The first failure number that locks, as <see cref="LoginThrottlePolicy"/> defines it (5 by default).</summary>
    public static int FirstLockingFailure(AuthSettings settings)
    {
        for (var failures = 1; failures <= 1000; failures++)
        {
            if (LoginThrottlePolicy.DelayAfter(failures, settings) > TimeSpan.Zero)
            {
                return failures;
            }
        }

        throw new InvalidOperationException("LoginThrottlePolicy never locks.");
    }

    /// <summary>The expected numbers for <paramref name="attempts"/> concurrent failed checks from a count of zero.</summary>
    public static BurstExpectation Expect(int attempts, AuthSettings settings)
    {
        var firstLock = FirstLockingFailure(settings);
        var unauthorized = Math.Min(attempts, firstLock - 1);
        return new BurstExpectation(
            attempts,
            Counted: Math.Min(attempts, firstLock),
            Unauthorized: unauthorized,
            LockedOut: attempts - unauthorized,
            Locks: attempts >= firstLock,
            LockFor: LoginThrottlePolicy.DelayAfter(firstLock, settings));
    }

    /// <summary>
    /// Sends <paramref name="count"/> requests that all wait on one gate, then releases the gate, so they overlap at the
    /// server. Returns the responses in index order.
    /// </summary>
    public static async Task<HttpResponseMessage[]> ReleaseTogetherAsync(int count, Func<int, Task<HttpResponseMessage>> send)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, count)
            .Select(async index =>
            {
                await gate.Task.WaitAsync(cancellation);
                return await send(index);
            })
            .ToArray();
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Checks one answer of a sign-in step: 200 (returned as is, the caller reads it), 401 with the stable
    /// <paramref name="invalidSlug"/>, or 429 <c>locked-out</c> with a <c>Retry-After</c>. Anything else (a 500 above all)
    /// fails the test with the body.
    /// </summary>
    public static async Task<HttpStatusCode> ReadOutcomeAsync(HttpResponseMessage response, string invalidSlug)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                return HttpStatusCode.OK;
            case HttpStatusCode.Unauthorized:
                await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, invalidSlug);
                return HttpStatusCode.Unauthorized;
            case HttpStatusCode.TooManyRequests:
                await response.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "locked-out");
                int.Parse(response.Header("Retry-After").ShouldNotBeNull(), CultureInfo.InvariantCulture).ShouldBeGreaterThanOrEqualTo(1);
                return HttpStatusCode.TooManyRequests;
            default:
                var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.Fail($"HTTP {(int)response.StatusCode} is neither 200, 401 nor the lockout answer: {text}");
                return response.StatusCode;
        }
    }

    /// <summary>
    /// Every answer of a burst of failed checks is 401 or the lockout answer, and the counts are exactly the policy's: the
    /// free failures get 401, the locking failure and everything after it get 429.
    /// </summary>
    public static async Task AssertBurstOutcomesAsync(HttpResponseMessage[] responses, BurstExpectation expected, string invalidSlug)
    {
        responses.Length.ShouldBe(expected.Attempts);
        var unauthorized = 0;
        var lockedOut = 0;
        foreach (var response in responses)
        {
            var outcome = await ReadOutcomeAsync(response, invalidSlug);
            if (outcome == HttpStatusCode.Unauthorized)
            {
                unauthorized++;
            }
            else
            {
                outcome.ShouldBe(HttpStatusCode.TooManyRequests, "a failed check answers 401, or 429 once locked");
                lockedOut++;
            }
        }

        unauthorized.ShouldBe(expected.Unauthorized, "the free failures are answered 401");
        lockedOut.ShouldBe(expected.LockedOut, "the locking failure and every attempt after it are answered 429");
    }

    /// <summary>
    /// The throttle columns after a burst on a fresh account: exactly the policy's count, a window opened during the burst,
    /// and a lock ending <see cref="BurstExpectation.LockFor"/> after the server's clock at the locking failure (sampled
    /// between <paramref name="before"/> and <paramref name="after"/>), or no lock at all below the first locking failure.
    /// </summary>
    public static void AssertStoredThrottle(ApplicationUser stored, BurstExpectation expected, DateTimeOffset before, DateTimeOffset after)
    {
        stored.AccessFailedCount.ShouldBe(expected.Counted, "exactly the failures the throttle rule counts, each one once");
        var windowStart = stored.FailedLoginWindowStartedAt.ShouldNotBeNull("the failures opened a window");
        (windowStart >= before.UtcDateTime && windowStart <= after.UtcDateTime).ShouldBeTrue(
            $"the window opened at the first failure, sampled between {before:O} and {after:O}, was {windowStart:O}");

        if (expected.Locks)
        {
            var end = stored.LockoutEnd.ShouldNotBeNull("the locking failure set a lock");
            (end >= before + expected.LockFor && end <= after + expected.LockFor).ShouldBeTrue(
                $"LockoutEnd {end:O} should be the locking failure's now plus {expected.LockFor} (now between {before:O} and {after:O})");
        }
        else
        {
            stored.LockoutEnd.ShouldBeNull("no lock below the first locking failure");
        }
    }

    /// <summary>A recovery code that is not one of <paramref name="codes"/> (the shape is valid, so it is counted as a failure).</summary>
    public static string WrongRecoveryCode(IEnumerable<string> codes)
    {
        var known = codes.ToHashSet(StringComparer.Ordinal);
        return new[] { "AAAAA-AAAAA", "BBBBB-BBBBB", "ZZZZZ-ZZZZZ" }.First(candidate => !known.Contains(candidate));
    }
}
