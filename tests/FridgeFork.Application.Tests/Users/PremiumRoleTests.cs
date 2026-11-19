using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The Premium rung of the role ladder (SuperAdmin ⊃ Admin ⊃ Premium ⊃ Pro ⊃ User): the enum order, the stored Identity
/// roles, the level read back from them, the capability matrix and the plan expiry rule.
/// </summary>
public sealed class PremiumRoleTests
{
    [Fact]
    public void TheLadderOrder_IsNoneUserProPremiumAdminSuperAdmin()
    {
        var ladder = Enum.GetValues<RoleLevel>().OrderBy(level => (int)level).ToArray();

        ladder.ShouldBe([RoleLevel.None, RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin, RoleLevel.SuperAdmin]);
        ((int)RoleLevel.Premium).ShouldBe(3);
        ((int)RoleLevel.Admin).ShouldBe(4);
        ((int)RoleLevel.SuperAdmin).ShouldBe(5);
    }

    [Fact]
    public void StoredRolesForPremium_AreExactlyPremiumProAndUser()
    {
        Roles.StoredRolesFor(RoleLevel.Premium).ShouldBe([Roles.Premium, Roles.Pro, Roles.User]);
    }

    [Theory]
    [InlineData(RoleLevel.User, new[] { "User" }, RoleLevel.User)]
    [InlineData(RoleLevel.Pro, new[] { "Pro", "User" }, RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium, new[] { "Premium", "Pro", "User" }, RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin, new[] { "Admin" }, RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin, new[] { "SuperAdmin", "Admin" }, RoleLevel.SuperAdmin)]
    public void LevelOf_ReadsBackTheStoredRolesOfEachLevel(RoleLevel level, string[] stored, RoleLevel expected)
    {
        Roles.StoredRolesFor(level).ShouldBe(stored);
        Roles.LevelOf(stored).ShouldBe(expected);
    }

    [Theory]
    [InlineData("premium", RoleLevel.Premium)]
    [InlineData("PREMIUM", RoleLevel.Premium)]
    [InlineData("pro", RoleLevel.Pro)]
    public void LevelOfRole_IsCaseInsensitiveAndKnowsPremium(string role, RoleLevel expected) =>
        Roles.LevelOf([role]).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.Premium, RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Premium, RoleLevel.Admin, false)]
    [InlineData(RoleLevel.Pro, RoleLevel.Premium, false)]
    [InlineData(RoleLevel.Admin, RoleLevel.Premium, true)]
    [InlineData(RoleLevel.SuperAdmin, RoleLevel.Premium, true)]
    [InlineData(RoleLevel.User, RoleLevel.Premium, false)]
    public void AtLeast_OrdersPremiumBetweenProAndAdmin(RoleLevel held, RoleLevel required, bool expected) =>
        Roles.AtLeast(Roles.StoredRolesFor(held), required).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void AdminAndSuperAdmin_HoldEverythingPremiumHas(RoleLevel level)
    {
        var roles = Roles.StoredRolesFor(level);
        Roles.AtLeast(roles, RoleLevel.Premium).ShouldBeTrue();
        Roles.AtLeast(roles, RoleLevel.Pro).ShouldBeTrue();
        Roles.AtLeast(roles, RoleLevel.User).ShouldBeTrue();
    }

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void HasPlanExpiry_IsTrueOnlyForProAndPremium(RoleLevel level, bool expected) =>
        PlanLevels.HasPlanExpiry(level).ShouldBe(expected);

    [Fact]
    public void Capabilities_OfPremium_EqualProExceptTheLimitsAndThePrint()
    {
        // Premium inherits the Pro matrix. The differences are the limits (spins, saves, SnapMyFridge) and printing any recipe.
        var premium = Capabilities.For(RoleLevel.Premium);
        var pro = Capabilities.For(RoleLevel.Pro);

        pro.SnapFridgeDailyLimit.ShouldBe(3);
        premium.SnapFridgeDailyLimit.ShouldBeNull();
        premium.RecipePrint.ShouldBe(RecipePrintRule.Any);
        pro.RecipePrint.ShouldBe(RecipePrintRule.Saved);
        (premium with
        {
            RecipeSpinLimit = pro.RecipeSpinLimit,
            MenuSpinLimit = pro.MenuSpinLimit,
            SavedRecipeLimit = pro.SavedRecipeLimit,
            SavedMenuLimit = pro.SavedMenuLimit,
            SnapFridgeDailyLimit = pro.SnapFridgeDailyLimit,
            RecipePrint = pro.RecipePrint,
            CustomMenuLimit = pro.CustomMenuLimit,
            CookbookLimit = pro.CookbookLimit,
            PlannerDaysAhead = pro.PlannerDaysAhead,
            ExtraFridgeLimit = pro.ExtraFridgeLimit,
        }).ShouldBe(pro);
    }

    [Theory]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    public void SpinSaveAndSearch_AreOpenToEverySignedInPlan(RoleLevel level, bool expected)
    {
        var caps = Capabilities.For(level);
        caps.CanSpinRecipes.ShouldBe(expected);
        caps.CanSpinMenus.ShouldBe(expected);
        caps.CanSaveMenus.ShouldBe(expected);
        caps.CanSaveRecipes.ShouldBe(expected);
        caps.CanSearchCatalogue.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    public void WebSearch_IsProAndAbove(RoleLevel level, bool expected) =>
        Capabilities.For(level).CanWebSearch.ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.User, 1)]
    [InlineData(RoleLevel.Pro, 3)]
    [InlineData(RoleLevel.Premium, 99)]
    [InlineData(RoleLevel.Admin, null)]
    public void SavedRecipeLimit_IsOneThreeNinetyNineThenNoCap(RoleLevel level, int? expected) =>
        Capabilities.For(level).SavedRecipeLimit.ShouldBe(expected);

    [Fact]
    public void PlanRequestEnum_KnowsThePremiumPlans()
    {
        RequestedPlan.PremiumMonthly.ShouldBe((RequestedPlan)3);
        RequestedPlan.PremiumYearly.ShouldBe((RequestedPlan)4);
    }
}
