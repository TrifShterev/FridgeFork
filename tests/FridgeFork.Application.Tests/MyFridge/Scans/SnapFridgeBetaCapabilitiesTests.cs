using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>
/// The SnapMyFridge beta as the capability matrix reports it (<c>GET /me</c>): <c>canSnapFridge</c> and
/// <c>snapFridgeInBeta</c> describe the same account, and they never both say yes.
/// </summary>
public sealed class SnapFridgeBetaCapabilitiesTests
{
    private static readonly RoleLevel[] Ladder =
        [RoleLevel.None, RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin, RoleLevel.SuperAdmin];

    private static SnapFridgeOptions Options(bool enabled = true, RoleLevel minLevel = RoleLevel.Pro) =>
        new() { Enabled = enabled, MinLevel = minLevel };

    [Theory]
    [InlineData(RoleLevel.None, RoleLevel.Pro, true, false, 0)]
    [InlineData(RoleLevel.User, RoleLevel.Admin, true, false, 0)]
    [InlineData(RoleLevel.Pro, RoleLevel.Pro, true, false, 3)]
    [InlineData(RoleLevel.Pro, RoleLevel.Premium, true, true, 0)]
    [InlineData(RoleLevel.Premium, RoleLevel.Premium, true, false, null)]
    [InlineData(RoleLevel.Pro, RoleLevel.Admin, true, true, 0)]
    [InlineData(RoleLevel.Premium, RoleLevel.Admin, true, true, 0)]
    [InlineData(RoleLevel.Admin, RoleLevel.Admin, true, false, null)]
    [InlineData(RoleLevel.SuperAdmin, RoleLevel.Admin, true, false, null)]
    [InlineData(RoleLevel.Pro, RoleLevel.Admin, false, false, 0)]
    [InlineData(RoleLevel.Admin, RoleLevel.Admin, false, false, 0)]
    public void Capabilities_ReportTheBetaAndTheLimit_ForEachCase(
        RoleLevel level,
        RoleLevel minLevel,
        bool enabled,
        bool expectedInBeta,
        int? expectedLimit)
    {
        var caps = Capabilities.For(level, snapFridge: Options(enabled, minLevel));

        caps.SnapFridgeInBeta.ShouldBe(expectedInBeta);
        caps.SnapFridgeDailyLimit.ShouldBe(expectedLimit);
    }

    [Fact]
    public void Capabilities_ProInTheBeta_HasNoScanAndALimitOfZero()
    {
        // The spec's example: a Pro account during an Admin-only beta.
        var caps = Capabilities.For(RoleLevel.Pro, snapFridge: Options(minLevel: RoleLevel.Admin));

        caps.CanSnapFridge.ShouldBeFalse();
        caps.SnapFridgeInBeta.ShouldBeTrue();
        caps.SnapFridgeDailyLimit.ShouldBe(0);
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void Capabilities_CanSnapFridgeAndInBeta_AreNeverBothTrue_ForEveryLevelMinLevelAndSwitch(RoleLevel level)
    {
        foreach (var minLevel in new[] { RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin, RoleLevel.SuperAdmin })
        {
            foreach (var enabled in new[] { true, false })
            {
                var caps = Capabilities.For(level, snapFridge: Options(enabled, minLevel));

                (caps.CanSnapFridge && caps.SnapFridgeInBeta).ShouldBeFalse();
            }
        }
    }

    [Fact]
    public void Capabilities_OverAllLevels_AgreeWithTheRules_ForTheDefaultOptions()
    {
        var options = new SnapFridgeOptions();
        foreach (var level in Ladder)
        {
            var caps = Capabilities.For(level, snapFridge: options);
            caps.SnapFridgeInBeta.ShouldBe(SnapFridgeRules.InBeta(level, options));
        }
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    public void Capabilities_BelowPro_IsNeverInTheBeta(RoleLevel level)
    {
        Capabilities.For(level, snapFridge: Options(minLevel: RoleLevel.Admin)).SnapFridgeInBeta.ShouldBeFalse();
    }
}

/// <summary>
/// <c>GET /plans</c> and <c>snapFridgeAvailable</c>: the Pro plan lists SnapMyFridge only while it is open from Pro.
/// </summary>
public sealed class PlansSnapFridgeAvailabilityTests
{
    [Fact]
    public void Compute_WithNullSnapFridgeOptions_UsesTheDefaults_AndReportsAvailable()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions(), snapFridge: null);

        plans.SnapFridgeAvailable.ShouldBeTrue();
    }

    [Fact]
    public void Compute_WithoutTheSecondArgument_ReportsAvailable()
    {
        GetPlansHandler.Compute(new PlansOptions()).SnapFridgeAvailable.ShouldBeTrue();
    }

    [Fact]
    public void Compute_WithMinLevelAdmin_ReportsNotAvailable()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions(), new SnapFridgeOptions { MinLevel = RoleLevel.Admin });

        plans.SnapFridgeAvailable.ShouldBeFalse();
    }

    [Fact]
    public void Compute_WithTheSwitchOff_ReportsNotAvailable()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions(), new SnapFridgeOptions { Enabled = false });

        plans.SnapFridgeAvailable.ShouldBeFalse();
    }

    [Fact]
    public void Compute_KeepsThePricesWhateverTheSnapFridgeSetting()
    {
        var withBeta = GetPlansHandler.Compute(new PlansOptions(), new SnapFridgeOptions { MinLevel = RoleLevel.Admin });
        var withoutBeta = GetPlansHandler.Compute(new PlansOptions(), null);

        withBeta.ProMonthly.ShouldBe(withoutBeta.ProMonthly);
        withBeta.ProYearly.ShouldBe(withoutBeta.ProYearly);
        withBeta.PremiumYearly.ShouldBe(withoutBeta.PremiumYearly);
    }

    [Fact]
    public void Handle_UsesTheConfiguredSnapFridgeOptions()
    {
        var handler = new GetPlansHandler(new PlansOptions(), new SnapFridgeOptions { MinLevel = RoleLevel.Admin });

        handler.Handle().SnapFridgeAvailable.ShouldBeFalse();
    }

    [Fact]
    public void Handle_WithNoSnapFridgeOptions_ReportsAvailable()
    {
        new GetPlansHandler(new PlansOptions()).Handle().SnapFridgeAvailable.ShouldBeTrue();
    }
}
