using FridgeFork.Application.Abstractions.Auth;

namespace FridgeFork.Application.Users.Auth;

/// <summary>
/// Progressive sign-in throttling. Failed passwords and TOTP codes share one counter per account, counted in a window
/// that starts at the first failure and lasts <see cref="AuthSettings.FailureWindow"/> (24 h). With the defaults:
/// failures 1–4 cost nothing; 5–9 lock for 30 s each, 10–14 for 1 min, 15–19 for 2 min, 20–24 for 4 min, doubling every
/// 5 failures up to <see cref="AuthSettings.MaxLockoutDuration"/> (24 h).
/// <code>delay(n) = n &lt; 5 ? 0 : min(30 s × 2^((n − 5) / 5), 24 h)</code> (integer division).
/// </summary>
public static class LoginThrottlePolicy
{
    /// <summary>
    /// How long the account is locked after its <paramref name="failures"/>-th failure in the current window
    /// (<see cref="TimeSpan.Zero"/> when that failure is still free). Never overflows: large counts give the cap.
    /// </summary>
    public static TimeSpan DelayAfter(int failures, AuthSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var cap = settings.MaxLockoutDuration;
        var delay = settings.FirstThrottleDelay;
        if (failures < settings.FreeFailedAttempts || delay <= TimeSpan.Zero || cap <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var steps = (failures - settings.FreeFailedAttempts) / Math.Max(1, settings.FailuresPerStep);

        // Doubles at most ~log2(cap / first) times before reaching the cap, so the loop stays short for any count.
        for (var step = 0; step < steps && delay < cap; step++)
        {
            delay = delay.Ticks > cap.Ticks / 2 ? cap : delay * 2;
        }

        return delay < cap ? delay : cap;
    }
}
