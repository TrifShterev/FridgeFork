using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// Progressive sign-in throttling: failures 1-4 are free, then 30 s for each of failures 5-9, doubling every 5 failures
/// (<c>delay(n) = n &lt; 5 ? 0 : min(30 s * 2^((n - 5) / 5), 24 h)</c>). Pure arithmetic over <see cref="AuthSettings"/>.
/// </summary>
public sealed class LoginThrottlePolicyTests
{
    private static readonly AuthSettings Defaults = new();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 30)]
    [InlineData(6, 30)]
    [InlineData(9, 30)]
    [InlineData(10, 60)]
    [InlineData(14, 60)]
    [InlineData(15, 120)]
    [InlineData(19, 120)]
    [InlineData(20, 240)]
    [InlineData(24, 240)]
    [InlineData(25, 480)]
    [InlineData(30, 960)]
    [InlineData(40, 3_840)]
    [InlineData(50, 15_360)]
    [InlineData(60, 61_440)] // 17.07 h, the last step below the cap
    [InlineData(64, 61_440)] // still the same step: 30 s * 2^11
    public void DelayAfter_FollowsTheDocumentedDoublingTable(int failures, int expectedSeconds)
    {
        LoginThrottlePolicy.DelayAfter(failures, Defaults).ShouldBe(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Theory]
    [InlineData(65)] // 30 s * 2^12 = 34 h, capped
    [InlineData(70)]
    [InlineData(100)]
    [InlineData(10_000)]
    [InlineData(int.MaxValue)]
    public void DelayAfter_IsCappedAtTwentyFourHours_AndNeverOverflows(int failures)
    {
        LoginThrottlePolicy.DelayAfter(failures, Defaults).ShouldBe(TimeSpan.FromHours(24));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(int.MinValue)]
    public void DelayAfter_ANegativeCount_IsZero(int failures)
    {
        LoginThrottlePolicy.DelayAfter(failures, Defaults).ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void DelayAfter_NeverDecreases_AsFailuresGrow_AndNeverExceedsTheCap()
    {
        var previous = TimeSpan.Zero;
        for (var failures = 0; failures <= 200; failures++)
        {
            var delay = LoginThrottlePolicy.DelayAfter(failures, Defaults);

            delay.ShouldBeGreaterThanOrEqualTo(previous);
            delay.ShouldBeLessThanOrEqualTo(Defaults.MaxLockoutDuration);
            previous = delay;
        }
    }

    [Fact]
    public void DelayAfter_ZeroFailuresPerStep_DoesNotThrow_AndDoublesOnEveryFailure()
    {
        var settings = new AuthSettings { FailuresPerStep = 0 };

        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.FromSeconds(30));
        LoginThrottlePolicy.DelayAfter(6, settings).ShouldBe(TimeSpan.FromSeconds(60));
        LoginThrottlePolicy.DelayAfter(7, settings).ShouldBe(TimeSpan.FromSeconds(120));
        LoginThrottlePolicy.DelayAfter(int.MaxValue, settings).ShouldBe(TimeSpan.FromHours(24));
    }

    [Fact]
    public void DelayAfter_NegativeFailuresPerStep_DoesNotThrow()
    {
        var settings = new AuthSettings { FailuresPerStep = -3 };

        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.FromSeconds(30));
        Should.NotThrow(() => LoginThrottlePolicy.DelayAfter(int.MaxValue, settings));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    public void DelayAfter_ANonPositiveFirstDelay_MeansNoThrottling(int firstDelaySeconds)
    {
        var settings = new AuthSettings { FirstThrottleDelay = TimeSpan.FromSeconds(firstDelaySeconds) };

        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.Zero);
        LoginThrottlePolicy.DelayAfter(50, settings).ShouldBe(TimeSpan.Zero);
        LoginThrottlePolicy.DelayAfter(int.MaxValue, settings).ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void DelayAfter_ANonPositiveCap_MeansNoThrottling()
    {
        var settings = new AuthSettings { MaxLockoutDuration = TimeSpan.Zero };

        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.Zero);
        LoginThrottlePolicy.DelayAfter(int.MaxValue, settings).ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void DelayAfter_ACapBelowTheFirstDelay_LimitsEvenTheFirstStep()
    {
        var settings = new AuthSettings { MaxLockoutDuration = TimeSpan.FromSeconds(10) };

        LoginThrottlePolicy.DelayAfter(4, settings).ShouldBe(TimeSpan.Zero);
        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.FromSeconds(10));
        LoginThrottlePolicy.DelayAfter(500, settings).ShouldBe(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(3, 2, 2, 0)]  // fewer than the free failures
    [InlineData(3, 2, 3, 30)] // the third failure is the first throttled one, and steps are 2 failures wide
    [InlineData(3, 2, 4, 30)]
    [InlineData(3, 2, 5, 60)]
    [InlineData(3, 2, 6, 60)]
    [InlineData(3, 2, 7, 120)]
    [InlineData(1, 1, 1, 30)]
    [InlineData(1, 1, 3, 120)]
    public void DelayAfter_HonoursCustomFreeAttemptsAndStepWidth(int free, int perStep, int failures, int expectedSeconds)
    {
        var settings = new AuthSettings { FreeFailedAttempts = free, FailuresPerStep = perStep };

        LoginThrottlePolicy.DelayAfter(failures, settings).ShouldBe(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public void DelayAfter_ACustomFirstDelayAndCap_ScaleTheTable()
    {
        var settings = new AuthSettings { FirstThrottleDelay = TimeSpan.FromMinutes(1), MaxLockoutDuration = TimeSpan.FromMinutes(5) };

        LoginThrottlePolicy.DelayAfter(5, settings).ShouldBe(TimeSpan.FromMinutes(1));
        LoginThrottlePolicy.DelayAfter(10, settings).ShouldBe(TimeSpan.FromMinutes(2));
        LoginThrottlePolicy.DelayAfter(15, settings).ShouldBe(TimeSpan.FromMinutes(4));
        LoginThrottlePolicy.DelayAfter(20, settings).ShouldBe(TimeSpan.FromMinutes(5)); // 8 min, capped
    }

    [Fact]
    public void DelayAfter_ANullSettingsObject_Throws()
    {
        Should.Throw<ArgumentNullException>(() => LoginThrottlePolicy.DelayAfter(5, null!));
    }

    [Fact]
    public void Defaults_AreTheProductRules()
    {
        Defaults.FreeFailedAttempts.ShouldBe(5);
        Defaults.FailuresPerStep.ShouldBe(5);
        Defaults.FirstThrottleDelay.ShouldBe(TimeSpan.FromSeconds(30));
        Defaults.FailureWindow.ShouldBe(TimeSpan.FromHours(24));
        Defaults.MaxLockoutDuration.ShouldBe(TimeSpan.FromHours(24));
    }
}
