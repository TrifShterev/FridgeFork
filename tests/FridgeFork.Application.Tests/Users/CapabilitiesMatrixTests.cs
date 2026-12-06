using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The capability matrix (<c>Capabilities.For</c>) against the target table of the plan rights rework, at every level of
/// the ladder: Guest (None), Free (User), Pro, Premium, Admin and SuperAdmin, with the default limits.
/// </summary>
public sealed class CapabilitiesMatrixTests
{
    [Theory]
    [InlineData(RoleLevel.None, 0, 0, 0, 0)]
    [InlineData(RoleLevel.User, 1, 1, 1, 1)]
    [InlineData(RoleLevel.Pro, 5, 5, 3, 3)]
    [InlineData(RoleLevel.Premium, null, null, 99, 99)]
    [InlineData(RoleLevel.Admin, null, null, null, null)]
    [InlineData(RoleLevel.SuperAdmin, null, null, null, null)]
    public void Limits_FollowTheTargetTable(RoleLevel level, int? recipeSpins, int? menuSpins, int? savedRecipes, int? savedMenus)
    {
        var caps = Capabilities.For(level);

        caps.RecipeSpinLimit.ShouldBe(recipeSpins);
        caps.MenuSpinLimit.ShouldBe(menuSpins);
        caps.SavedRecipeLimit.ShouldBe(savedRecipes);
        caps.SavedMenuLimit.ShouldBe(savedMenus);
    }

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void SpinSaveSearchAndShoppingList_OpenToEverySignedInPlan(RoleLevel level, bool expected)
    {
        var caps = Capabilities.For(level);

        caps.CanSpinRecipes.ShouldBe(expected);
        caps.CanSpinMenus.ShouldBe(expected);
        caps.CanSaveRecipes.ShouldBe(expected);
        caps.CanSaveMenus.ShouldBe(expected);
        caps.CanSearchCatalogue.ShouldBe(expected);
        caps.CanUseShoppingList.ShouldBe(expected);
        caps.CanPrintShoppingList.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.None, RecipePrintRule.None)]
    [InlineData(RoleLevel.User, RecipePrintRule.None)]
    [InlineData(RoleLevel.Pro, RecipePrintRule.Saved)]
    [InlineData(RoleLevel.Premium, RecipePrintRule.Any)]
    [InlineData(RoleLevel.Admin, RecipePrintRule.Any)]
    [InlineData(RoleLevel.SuperAdmin, RecipePrintRule.Any)]
    public void RecipePrint_IsNoneFreeSavedForProAndAnyFromPremium(RoleLevel level, RecipePrintRule expected) =>
        Capabilities.For(level).RecipePrint.ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void WebSearch_IsProAndAbove(RoleLevel level, bool expected) =>
        Capabilities.For(level).CanWebSearch.ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.None, false, false)]
    [InlineData(RoleLevel.User, false, false)]
    [InlineData(RoleLevel.Pro, false, false)]
    [InlineData(RoleLevel.Premium, false, false)]
    [InlineData(RoleLevel.Admin, true, false)]
    [InlineData(RoleLevel.SuperAdmin, true, true)]
    public void UserAndAdminManagement_AdminAndUpManagesUsers_OnlySuperAdminManagesAdmins(RoleLevel level, bool users, bool admins)
    {
        var caps = Capabilities.For(level);

        caps.CanManageUsers.ShouldBe(users);
        caps.CanManageAdmins.ShouldBe(admins);
    }

    [Theory]
    [InlineData(RoleLevel.Premium, false)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void RecipeManagementAndModeration_AdminAndUp(RoleLevel level, bool expected)
    {
        var caps = Capabilities.For(level);

        caps.CanManageRecipes.ShouldBe(expected);
        caps.CanModerateComments.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.None, 0)]
    [InlineData(RoleLevel.User, 0)]
    [InlineData(RoleLevel.Pro, 3)]
    [InlineData(RoleLevel.Premium, null)]
    [InlineData(RoleLevel.Admin, null)]
    public void SnapFridgePhotos_ProHasThreeAndPremiumNoLimit(RoleLevel level, int? expected) =>
        Capabilities.For(level).SnapFridgeDailyLimit.ShouldBe(expected);

    [Fact]
    public void RecipePrintAndShoppingListPrint_ReplaceTheOldCanPrintFlag()
    {
        // CanPrint was replaced by RecipePrint (none/saved/any) and CanPrintShoppingList.
        var caps = Capabilities.For(RoleLevel.Pro);

        caps.RecipePrint.ShouldBe(RecipePrintRule.Saved);
        caps.CanPrintShoppingList.ShouldBeTrue();
    }

    [Fact]
    public void ANonDefaultLimitsOption_ChangesOnlyTheLimits()
    {
        var limits = new PlanLimitsOptions { Pro = new PlanTierLimits { RecipeSpins = 7, MenuSpins = 2, SavedRecipes = 4, SavedMenus = 6 } };

        var pro = Capabilities.For(RoleLevel.Pro, limits);

        pro.RecipeSpinLimit.ShouldBe(7);
        pro.MenuSpinLimit.ShouldBe(2);
        pro.SavedRecipeLimit.ShouldBe(4);
        pro.SavedMenuLimit.ShouldBe(6);
        pro.RecipePrint.ShouldBe(RecipePrintRule.Saved);
        pro.CanWebSearch.ShouldBeTrue();
    }

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, false)]
    [InlineData(RoleLevel.Premium, false)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void ManagingAi_IsSuperAdminOnly(RoleLevel level, bool expected) =>
        Capabilities.For(level).CanManageAi.ShouldBe(expected);

    // ---------------------------------------------------------------- company capabilities

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, false)]
    [InlineData(RoleLevel.Premium, false)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void ManagingOrganizations_IsSuperAdminOnly(RoleLevel level, bool expected) =>
        Capabilities.For(level).CanManageOrganizations.ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void TheCompanyTools_AreNeverDerivedFromTheLevel(RoleLevel level)
    {
        // Admin and SuperAdmin do not get the company tools either: they are not company admins.
        var caps = Capabilities.For(level);

        caps.CanManageCompanyUsers.ShouldBeFalse();
        caps.CanModerateCompanyRecipes.ShouldBeFalse();
    }

    private static FridgeFork.Application.Abstractions.Auth.UserAccount Account(
        RoleLevel level,
        bool companyAdmin,
        Guid? organizationId,
        bool organizationActive) => new(
            Guid.NewGuid(),
            "a@example.test",
            "A",
            companyAdmin ? [.. Roles.StoredRolesFor(level), Roles.CompanyAdmin] : Roles.StoredRolesFor(level),
            TwoFactorEnabled: false,
            HasAuthenticatorKey: false,
            LockoutEnd: null,
            EmailConfirmed: true,
            OrganizationId: organizationId,
            OrganizationName: organizationId is null ? null : "E2E Company",
            OrganizationActive: organizationActive);

    [Fact]
    public void ACompanyAdminOfAnActiveCompany_GetsTheCompanyTools_AndPremiumLimits()
    {
        var caps = Capabilities.For(Account(RoleLevel.Premium, true, Guid.NewGuid(), true), new PlanLimitsOptions());

        caps.CanManageCompanyUsers.ShouldBeTrue();
        caps.CanModerateCompanyRecipes.ShouldBeTrue();
        caps.CanManageOrganizations.ShouldBeFalse();
        caps.CanManageUsers.ShouldBeFalse();
        caps.CanManageAdmins.ShouldBeFalse();
        caps.CanManageRecipes.ShouldBeFalse();
        caps.SavedRecipeLimit.ShouldBe(99);
    }

    [Fact]
    public void ACompanyAdminOfADeactivatedCompany_LosesTheCompanyTools()
    {
        var caps = Capabilities.For(Account(RoleLevel.Premium, true, Guid.NewGuid(), false), new PlanLimitsOptions());

        caps.CanManageCompanyUsers.ShouldBeFalse();
        caps.CanModerateCompanyRecipes.ShouldBeFalse();
    }

    [Fact]
    public void AnOrdinaryMember_GetsNoCompanyTools()
    {
        var caps = Capabilities.For(Account(RoleLevel.Pro, false, Guid.NewGuid(), true), new PlanLimitsOptions());

        caps.CanManageCompanyUsers.ShouldBeFalse();
        caps.CanModerateCompanyRecipes.ShouldBeFalse();
    }

    [Fact]
    public void TheCompanyAdminRole_WithoutAnOrganization_GetsNoCompanyTools() =>
        Capabilities.For(Account(RoleLevel.Premium, true, null, true), new PlanLimitsOptions()).CanManageCompanyUsers.ShouldBeFalse();

    [Fact]
    public void AnAdminAccount_InAnOrganization_IsNotACompanyAdmin()
    {
        var caps = Capabilities.For(Account(RoleLevel.Admin, false, Guid.NewGuid(), true), new PlanLimitsOptions());

        caps.CanManageCompanyUsers.ShouldBeFalse();
        caps.CanManageUsers.ShouldBeTrue();
    }
}
