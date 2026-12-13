using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Configuration;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The My Kitchen limits (custom menus, cookbooks, planner horizon) in <see cref="PlanLimitsOptions"/> and the
/// capability matrix: defaults per tier, the normalisation and the "includes" rule, binding from configuration, and the
/// <c>Can*</c> flags that the frontend reads from <c>GET /me</c>.
/// </summary>
public sealed class KitchenPlanLimitsTests
{
    [Fact]
    public void Defaults_AreFreeZeroProNineteenNineteenFourteenPremiumNinetyNineNinetyNine366()
    {
        var limits = new PlanLimitsOptions();

        limits.Free.CustomMenus.ShouldBe(0);
        limits.Free.Cookbooks.ShouldBe(0);
        limits.Free.PlannerDaysAhead.ShouldBe(0);

        limits.Pro.CustomMenus.ShouldBe(19);
        limits.Pro.Cookbooks.ShouldBe(19);
        limits.Pro.PlannerDaysAhead.ShouldBe(14);

        limits.Premium.CustomMenus.ShouldBe(99);
        limits.Premium.Cookbooks.ShouldBe(99);
        limits.Premium.PlannerDaysAhead.ShouldBe(366);
    }

    [Theory]
    [InlineData(RoleLevel.User, 0, 0, 0)]
    [InlineData(RoleLevel.Pro, 19, 19, 14)]
    [InlineData(RoleLevel.Premium, 99, 99, 366)]
    [InlineData(RoleLevel.Admin, null, null, null)]
    [InlineData(RoleLevel.SuperAdmin, null, null, null)]
    public void For_ReadsTheKitchenFieldsOfEachLevel(RoleLevel level, int? customMenus, int? cookbooks, int? plannerDays)
    {
        var tier = new PlanLimitsOptions().For(level);

        tier.CustomMenus.ShouldBe(customMenus);
        tier.Cookbooks.ShouldBe(cookbooks);
        tier.PlannerDaysAhead.ShouldBe(plannerDays);
    }

    [Fact]
    public void For_Guest_HasNoKitchenFeatures()
    {
        var guest = new PlanLimitsOptions().For(RoleLevel.None);

        guest.CustomMenus.ShouldBe(0);
        guest.Cookbooks.ShouldBe(0);
        guest.PlannerDaysAhead.ShouldBe(0);
    }

    [Fact]
    public void ANegativeKitchenValue_CountsAsZero()
    {
        var limits = new PlanLimitsOptions
        {
            Pro = new PlanTierLimits { CustomMenus = -2, Cookbooks = -1, PlannerDaysAhead = -30 },
        };

        var pro = limits.For(RoleLevel.Pro);
        pro.CustomMenus.ShouldBe(0);
        pro.Cookbooks.ShouldBe(0);
        pro.PlannerDaysAhead.ShouldBe(0);
    }

    [Fact]
    public void Includes_IsUnlimitedOrAboveZero()
    {
        PlanTierLimits.Includes(null).ShouldBeTrue();
        PlanTierLimits.Includes(1).ShouldBeTrue();
        PlanTierLimits.Includes(0).ShouldBeFalse();
        PlanTierLimits.Includes(-1).ShouldBeFalse();
    }

    [Fact]
    public void Normalized_RaisesNegativeKitchenValuesToZeroAndKeepsNulls()
    {
        var tier = new PlanTierLimits { CustomMenus = -4, Cookbooks = null, PlannerDaysAhead = 7 }.Normalized();

        tier.CustomMenus.ShouldBe(0);
        tier.Cookbooks.ShouldBeNull();
        tier.PlannerDaysAhead.ShouldBe(7);
    }

    [Fact]
    public void BindingFromConfiguration_ReadsTheKitchenKeys()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Limits:Pro:CustomMenus"] = "5",
                ["Limits:Pro:Cookbooks"] = "4",
                ["Limits:Premium:PlannerDaysAhead"] = "60",
            })
            .Build();

        var limits = configuration.GetSection(PlanLimitsOptions.SectionName).Get<PlanLimitsOptions>()!;

        limits.Pro.CustomMenus.ShouldBe(5);
        limits.Pro.Cookbooks.ShouldBe(4);
        limits.Pro.PlannerDaysAhead.ShouldBe(14, "a value missing from configuration keeps its default");
        limits.Premium.PlannerDaysAhead.ShouldBe(60);
    }

    // ---------------------------------------------------------------- capabilities

    [Fact]
    public void Capabilities_Guest_CannotUseTheKitchenFeatures()
    {
        var guest = Capabilities.For(RoleLevel.None);

        guest.CanBuildMenus.ShouldBeFalse();
        guest.CanUseCookbooks.ShouldBeFalse();
        guest.CanUsePlanner.ShouldBeFalse();
    }

    [Fact]
    public void Capabilities_Free_HasTheFlagsOffAndTheLimitsZero()
    {
        var free = Capabilities.For(RoleLevel.User);

        free.CanBuildMenus.ShouldBeFalse();
        free.CustomMenuLimit.ShouldBe(0);
        free.CanUseCookbooks.ShouldBeFalse();
        free.CookbookLimit.ShouldBe(0);
        free.CanUsePlanner.ShouldBeFalse();
        free.PlannerDaysAhead.ShouldBe(0);
    }

    [Fact]
    public void Capabilities_Pro_HasTheFlagsOnAndTheLimitsPositive()
    {
        var pro = Capabilities.For(RoleLevel.Pro);

        pro.CanBuildMenus.ShouldBeTrue();
        pro.CustomMenuLimit.ShouldBe(19);
        pro.CanUseCookbooks.ShouldBeTrue();
        pro.CookbookLimit.ShouldBe(19);
        pro.CanUsePlanner.ShouldBeTrue();
        pro.PlannerDaysAhead.ShouldBe(14);
    }

    [Fact]
    public void Capabilities_Premium_HasTheConfiguredLimits()
    {
        var premium = Capabilities.For(RoleLevel.Premium);

        premium.CanBuildMenus.ShouldBeTrue();
        premium.CustomMenuLimit.ShouldBe(99);
        premium.CookbookLimit.ShouldBe(99);
        premium.PlannerDaysAhead.ShouldBe(366);
    }

    [Fact]
    public void Capabilities_Admin_IsUnlimited()
    {
        var admin = Capabilities.For(RoleLevel.Admin);

        admin.CanBuildMenus.ShouldBeTrue();
        admin.CustomMenuLimit.ShouldBeNull();
        admin.CanUseCookbooks.ShouldBeTrue();
        admin.CookbookLimit.ShouldBeNull();
        admin.CanUsePlanner.ShouldBeTrue();
        admin.PlannerDaysAhead.ShouldBeNull();
    }

    [Fact]
    public void Capabilities_ZeroConfiguredLimit_TurnsTheFlagOffEvenForPro()
    {
        var limits = new PlanLimitsOptions { Pro = new PlanTierLimits { CustomMenus = 0, Cookbooks = 0, PlannerDaysAhead = 0 } };

        var pro = Capabilities.For(RoleLevel.Pro, limits);

        pro.CanBuildMenus.ShouldBeFalse();
        pro.CanUseCookbooks.ShouldBeFalse();
        pro.CanUsePlanner.ShouldBeFalse();
    }
}
