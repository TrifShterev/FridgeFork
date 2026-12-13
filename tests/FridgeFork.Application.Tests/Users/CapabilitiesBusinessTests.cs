using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The Business tier in the capability matrix: unlimited limits, a 366-day planner, Premium features, never staff rights.</summary>
public sealed class CapabilitiesBusinessTests
{
    private static CapabilitiesDto Business(RoleLevel level) => Capabilities.For(new EffectivePlan(level, Business: true));

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void ABusinessMember_HasNoCaps_ExceptThePlannerHorizon(RoleLevel level)
    {
        var caps = Business(level);

        caps.HasBusinessPlan.ShouldBeTrue();
        caps.RecipeSpinLimit.ShouldBeNull();
        caps.MenuSpinLimit.ShouldBeNull();
        caps.SavedRecipeLimit.ShouldBeNull();
        caps.SavedMenuLimit.ShouldBeNull();
        caps.CustomMenuLimit.ShouldBeNull();
        caps.CookbookLimit.ShouldBeNull();
        caps.ExtraFridgeLimit.ShouldBeNull();
        caps.SnapFridgeDailyLimit.ShouldBeNull();
        caps.PlannerDaysAhead.ShouldBe(366);
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    public void ABusinessMember_GetsThePremiumFeatures(RoleLevel level)
    {
        var caps = Business(level);

        caps.CanSnapFridge.ShouldBeTrue();
        caps.CanBuildMenus.ShouldBeTrue();
        caps.CanUseCookbooks.ShouldBeTrue();
        caps.CanUsePlanner.ShouldBeTrue();
        caps.CanSaveFridges.ShouldBeTrue();
        caps.RecipePrint.ShouldBe(Capabilities.For(RoleLevel.Premium).RecipePrint);
    }

    [Fact]
    public void Business_NeverGrantsStaffRights()
    {
        var caps = Business(RoleLevel.Premium);

        caps.CanManageUsers.ShouldBeFalse();
        caps.CanManageAdmins.ShouldBeFalse();
        caps.CanManageRecipes.ShouldBeFalse();
        caps.CanManageOrganizations.ShouldBeFalse();
        caps.CanManageAi.ShouldBeFalse();
    }

    [Fact]
    public void WithoutBusiness_TheProLimitsStay()
    {
        var caps = Capabilities.For(RoleLevel.Pro);

        caps.HasBusinessPlan.ShouldBeFalse();
        caps.SavedRecipeLimit.ShouldBe(49);
        caps.RecipeSpinLimit.ShouldBe(9);
        caps.PlannerDaysAhead.ShouldBe(14);
    }

    [Fact]
    public void AGuest_IsNeverBusiness()
    {
        var caps = Capabilities.For(new EffectivePlan(RoleLevel.None, Business: true));

        caps.HasBusinessPlan.ShouldBeFalse();
        caps.CanSaveRecipes.ShouldBeFalse();
    }
}
