using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Tests.Users;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>
/// Who may scan and how many times a day (plan sections 6, 12 and 7), at every level of the ladder, with the feature switch
/// and the minimum level from configuration. Also the access check every SnapMyFridge handler runs first.
/// </summary>
public sealed class SnapFridgeRulesTests
{
    private static readonly RoleLevel[] Ladder = [RoleLevel.None, RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin, RoleLevel.SuperAdmin];

    private static SnapFridgeOptions Options(bool enabled = true, RoleLevel minLevel = RoleLevel.Pro, int proLimit = 3) =>
        new() { Enabled = enabled, MinLevel = minLevel, ProDailyLimit = proLimit };

    // ---------------------------------------------------------------- the daily limit and the switch

    [Theory]
    [InlineData(RoleLevel.None, false, 0)]
    [InlineData(RoleLevel.User, false, 0)]
    [InlineData(RoleLevel.Pro, true, 3)]
    [InlineData(RoleLevel.Premium, true, null)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public void DefaultOptions_ProHasThreeADay_AndEveryLevelAbovePremiumHasNoLimit(RoleLevel level, bool canScan, int? limit)
    {
        SnapFridgeRules.CanSnap(level, Options()).ShouldBe(canScan);
        SnapFridgeRules.DailyLimitFor(level, Options()).ShouldBe(limit);
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void Disabled_NobodyCanScan_AtAnyLevel(RoleLevel level)
    {
        SnapFridgeRules.CanSnap(level, Options(enabled: false)).ShouldBeFalse();
        SnapFridgeRules.DailyLimitFor(level, Options(enabled: false)).ShouldBe(0);
    }

    [Theory]
    [InlineData(RoleLevel.None, false, 0)]
    [InlineData(RoleLevel.User, false, 0)]
    [InlineData(RoleLevel.Pro, false, 0)]
    [InlineData(RoleLevel.Premium, false, 0)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public void MinLevelAdmin_OnlyAdminsScan_AndTheyHaveNoLimit(RoleLevel level, bool canScan, int? limit)
    {
        // The beta: Admins first, then Pro and Premium (plan section 17, phase 4).
        var options = Options(minLevel: RoleLevel.Admin);
        SnapFridgeRules.CanSnap(level, options).ShouldBe(canScan);
        SnapFridgeRules.DailyLimitFor(level, options).ShouldBe(limit);
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.None)]
    public void MinLevelBelowPro_CountsAsPro(RoleLevel minLevel)
    {
        var options = Options(minLevel: minLevel);

        options.RequiredLevel.ShouldBe(RoleLevel.Pro);
        SnapFridgeRules.CanSnap(RoleLevel.User, options).ShouldBeFalse();
        SnapFridgeRules.CanSnap(RoleLevel.Pro, options).ShouldBeTrue();
    }

    [Fact]
    public void ProLimit_IsConfigurable_AndNeverNegative()
    {
        SnapFridgeRules.DailyLimitFor(RoleLevel.Pro, Options(proLimit: 5)).ShouldBe(5);
        SnapFridgeRules.DailyLimitFor(RoleLevel.Pro, Options(proLimit: -2)).ShouldBe(0);
    }

    [Fact]
    public void Defaults_MatchThePlan()
    {
        var defaults = new SnapFridgeOptions();

        defaults.Enabled.ShouldBeTrue();
        defaults.MinLevel.ShouldBe(RoleLevel.Pro);
        defaults.ProDailyLimit.ShouldBe(9);
        defaults.PoorPhotoAllowance.ShouldBe(3);
        defaults.MonthlyCap.ShouldBe(20_000);
        defaults.MaxImageEdge.ShouldBe(1280);
        defaults.HistoryRetentionDays.ShouldBe(90);
        SnapFridgeRules.DuplicateWindow.ShouldBe(TimeSpan.FromHours(24));
        SnapFridgeRules.StaleProcessingAfter.ShouldBe(TimeSpan.FromMinutes(5));
    }

    // ---------------------------------------------------------------- Capabilities.For at every level

    [Theory]
    [InlineData(RoleLevel.None, false, 0)]
    [InlineData(RoleLevel.User, false, 0)]
    [InlineData(RoleLevel.Pro, true, 9)]
    [InlineData(RoleLevel.Premium, true, null)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public void Capabilities_ExposeTheScanRulesAtEveryLevel(RoleLevel level, bool canScan, int? limit)
    {
        // A guest never gets this answer (GET /me is 401); the matrix is asserted for the levels that exist.
        var caps = Capabilities.For(level);

        caps.CanSnapFridge.ShouldBe(canScan);
        caps.SnapFridgeDailyLimit.ShouldBe(limit);
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void Capabilities_WithTheFeatureSwitchedOff_ReportNoScanAtAnyLevel(RoleLevel level)
    {
        var caps = Capabilities.For(level, snapFridge: Options(enabled: false));

        caps.CanSnapFridge.ShouldBeFalse();
        caps.SnapFridgeDailyLimit.ShouldBe(0);
    }

    [Theory]
    [InlineData(RoleLevel.Pro, false, 0)]
    [InlineData(RoleLevel.Premium, false, 0)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public void Capabilities_WithMinLevelAdmin_ReportTheBetaRule(RoleLevel level, bool canScan, int? limit)
    {
        var caps = Capabilities.For(level, snapFridge: Options(minLevel: RoleLevel.Admin));

        caps.CanSnapFridge.ShouldBe(canScan);
        caps.SnapFridgeDailyLimit.ShouldBe(limit);
    }

    [Fact]
    public void Capabilities_OfEveryLevel_AgreeWithTheRulesExactly()
    {
        // The matrix must not re-derive the rules; it asks SnapFridgeRules.
        var options = Options();
        foreach (var level in Ladder)
        {
            var caps = Capabilities.For(level, snapFridge: options);
            caps.CanSnapFridge.ShouldBe(SnapFridgeRules.CanSnap(level, options));
            caps.SnapFridgeDailyLimit.ShouldBe(SnapFridgeRules.DailyLimitFor(level, options));
        }
    }

    // ---------------------------------------------------------------- the access check every handler runs first

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<(Guid UserId, EffectivePlan Plan)> Require(TestCaller caller, SnapFridgeOptions options, CompanyMembership? membership = null) =>
        SnapFridgeAccess.RequireAsync(caller, PlanAccessKit.For(caller, membership), options, Token);

    [Fact]
    public async Task AGuest_IsRefusedWith401_BeforeAnyOtherRule()
    {
        // Even with the switch off, a guest is first told to sign in.
        await Should.ThrowAsync<AccessDeniedException>(() => Require(TestCaller.Guest, Options(enabled: false)));
        await Should.ThrowAsync<AccessDeniedException>(() => Require(TestCaller.Guest, Options()));
    }

    [Fact]
    public async Task AUser_IsRefusedWith403FeatureRequiresPro()
    {
        var ex = await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.User), Options()));

        ex.Code.ShouldBe(ForbiddenCodes.FeatureRequiresPro);
    }

    [Fact]
    public async Task TheSwitchOff_IsRefusedWith403FeatureDisabled_EvenForAPremium()
    {
        var ex = await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.Premium), Options(enabled: false)));

        ex.Code.ShouldBe(ForbiddenCodes.FeatureDisabled);
    }

    [Fact]
    public async Task AProAndAPremium_PassTheCheck_WithTheirLevel()
    {
        (await Require(TestCaller.At(RoleLevel.Pro), Options())).Plan.Level.ShouldBe(RoleLevel.Pro);
        (await Require(TestCaller.At(RoleLevel.Premium), Options())).Plan.Level.ShouldBe(RoleLevel.Premium);
    }

    [Fact]
    public async Task AUserOfAnActiveBusinessOrganization_ScansLikeAPremium()
    {
        var business = PlanAccessKit.Business(PlanAccessKit.Now.AddDays(30));

        var (_, plan) = await Require(TestCaller.At(RoleLevel.User), Options(), business);

        plan.IsBusiness.ShouldBeTrue();
        plan.FeatureLevel.ShouldBe(RoleLevel.Premium);
    }

    [Fact]
    public async Task AUserOfAnExpiredBusinessOrganization_IsRefusedWith403FeatureRequiresPro()
    {
        var expired = PlanAccessKit.Business(PlanAccessKit.Now.AddDays(-1));

        var ex = await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.User), Options(), expired));

        ex.Code.ShouldBe(ForbiddenCodes.FeatureRequiresPro);
    }

    [Fact]
    public async Task MinLevelAdmin_RefusesAProWithFeatureInBeta_AndAdmitsAnAdmin()
    {
        // A Pro account already pays for the feature: during the beta it is told "in beta", not "needs Pro".
        var options = Options(minLevel: RoleLevel.Admin);

        (await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.Pro), options)))
            .Code.ShouldBe(ForbiddenCodes.FeatureInBeta);
        (await Require(TestCaller.At(RoleLevel.Admin), options)).Plan.Level.ShouldBe(RoleLevel.Admin);
    }

    [Fact]
    public async Task MinLevelAdmin_RefusesAPremiumWithFeatureInBeta_TooAndAUserWithFeatureRequiresPro()
    {
        var options = Options(minLevel: RoleLevel.Admin);

        (await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.Premium), options)))
            .Code.ShouldBe(ForbiddenCodes.FeatureInBeta);
        (await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.User), options)))
            .Code.ShouldBe(ForbiddenCodes.FeatureRequiresPro);
    }

    [Fact]
    public async Task TheSwitchOff_WinsOverTheBeta_AndAProIsRefusedWithFeatureDisabled()
    {
        var options = Options(enabled: false, minLevel: RoleLevel.Admin);

        (await Should.ThrowAsync<ActionForbiddenException>(() => Require(TestCaller.At(RoleLevel.Pro), options)))
            .Code.ShouldBe(ForbiddenCodes.FeatureDisabled);
    }

    // ---------------------------------------------------------------- 
    // ---------------------------------------------------------------- the beta truth table (InBeta)

    /// <summary>
    /// Every level × MinLevel × Enabled. Written out by hand, not derived from the rule under test: a Pro or Premium
    /// account is in the beta only when the feature is on and the required level is above its own.
    /// </summary>
    public static TheoryData<RoleLevel, RoleLevel, bool, bool> BetaTable => new()
    {
        // MinLevel Pro (the launch setting): nobody is in the beta.
        { RoleLevel.None, RoleLevel.Pro, true, false },
        { RoleLevel.User, RoleLevel.Pro, true, false },
        { RoleLevel.Pro, RoleLevel.Pro, true, false },
        { RoleLevel.Premium, RoleLevel.Pro, true, false },
        { RoleLevel.Admin, RoleLevel.Pro, true, false },
        { RoleLevel.SuperAdmin, RoleLevel.Pro, true, false },
        { RoleLevel.None, RoleLevel.Pro, false, false },
        { RoleLevel.User, RoleLevel.Pro, false, false },
        { RoleLevel.Pro, RoleLevel.Pro, false, false },
        { RoleLevel.Premium, RoleLevel.Pro, false, false },
        { RoleLevel.Admin, RoleLevel.Pro, false, false },
        { RoleLevel.SuperAdmin, RoleLevel.Pro, false, false },
        // MinLevel Premium: Pro is held back, Premium and above scan.
        { RoleLevel.None, RoleLevel.Premium, true, false },
        { RoleLevel.User, RoleLevel.Premium, true, false },
        { RoleLevel.Pro, RoleLevel.Premium, true, true },
        { RoleLevel.Premium, RoleLevel.Premium, true, false },
        { RoleLevel.Admin, RoleLevel.Premium, true, false },
        { RoleLevel.SuperAdmin, RoleLevel.Premium, true, false },
        { RoleLevel.None, RoleLevel.Premium, false, false },
        { RoleLevel.User, RoleLevel.Premium, false, false },
        { RoleLevel.Pro, RoleLevel.Premium, false, false },
        { RoleLevel.Premium, RoleLevel.Premium, false, false },
        { RoleLevel.Admin, RoleLevel.Premium, false, false },
        { RoleLevel.SuperAdmin, RoleLevel.Premium, false, false },
        // MinLevel Admin: Pro and Premium are in the beta; Admin and above scan.
        { RoleLevel.None, RoleLevel.Admin, true, false },
        { RoleLevel.User, RoleLevel.Admin, true, false },
        { RoleLevel.Pro, RoleLevel.Admin, true, true },
        { RoleLevel.Premium, RoleLevel.Admin, true, true },
        { RoleLevel.Admin, RoleLevel.Admin, true, false },
        { RoleLevel.SuperAdmin, RoleLevel.Admin, true, false },
        { RoleLevel.None, RoleLevel.Admin, false, false },
        { RoleLevel.User, RoleLevel.Admin, false, false },
        { RoleLevel.Pro, RoleLevel.Admin, false, false },
        { RoleLevel.Premium, RoleLevel.Admin, false, false },
        { RoleLevel.Admin, RoleLevel.Admin, false, false },
        { RoleLevel.SuperAdmin, RoleLevel.Admin, false, false },
    };

    [Theory]
    [MemberData(nameof(BetaTable))]
    public void InBeta_IsTrueOnlyForProAndAboveHeldBackByTheMinLevel(RoleLevel level, RoleLevel minLevel, bool enabled, bool expected)
    {
        SnapFridgeRules.InBeta(level, Options(enabled: enabled, minLevel: minLevel)).ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void InBeta_NeverTrueForAGuestOrAUserOrWhenTheSwitchIsOff(RoleLevel level)
    {
        // Below Pro the plan does not include the feature, so it is not "in beta" for them at any MinLevel.
        foreach (var minLevel in new[] { RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin })
        {
            SnapFridgeRules.InBeta(level, Options(enabled: false, minLevel: minLevel)).ShouldBeFalse();
        }

        if (level < RoleLevel.Pro)
        {
            SnapFridgeRules.InBeta(level, Options(minLevel: RoleLevel.Admin)).ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void InBeta_AndCanSnap_AreNeverBothTrue_ForEveryMinLevelAndSwitch(RoleLevel level)
    {
        foreach (var minLevel in new[] { RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin })
        {
            foreach (var enabled in new[] { true, false })
            {
                var options = Options(enabled: enabled, minLevel: minLevel);
                (SnapFridgeRules.InBeta(level, options) && SnapFridgeRules.CanSnap(level, options)).ShouldBeFalse();
            }
        }
    }

    // ---------------------------------------------------------------- AvailableToPro

    [Theory]
    [InlineData(RoleLevel.None, true)]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, false)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void AvailableToPro_IsTrueOnlyWhileTheRequiredLevelIsPro(RoleLevel minLevel, bool expected)
    {
        // Below Pro counts as Pro, so a MinLevel of None or User is still "available to Pro".
        SnapFridgeRules.AvailableToPro(Options(minLevel: minLevel)).ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Admin)]
    public void AvailableToPro_IsFalseWhenTheSwitchIsOff(RoleLevel minLevel)
    {
        SnapFridgeRules.AvailableToPro(Options(enabled: false, minLevel: minLevel)).ShouldBeFalse();
    }

    [Fact]
    public void AvailableToPro_IsTrueByDefault()
    {
        SnapFridgeRules.AvailableToPro(new SnapFridgeOptions()).ShouldBeTrue();
    }
}
