using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Configuration;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The <c>Limits</c> configuration section (<see cref="PlanLimitsOptions"/>): its defaults, how a tier is read for each
/// level (null = unlimited, negative = 0, Admin and up unlimited), the binding from configuration, and the limits that
/// <c>GET /plans</c> reports.
/// </summary>
public sealed class PlanLimitsOptionsTests
{
    [Fact]
    public void TheDefaults_AreTheTargetTable()
    {
        var limits = new PlanLimitsOptions();

        limits.Free.ShouldBe(new PlanTierLimits { RecipeSpins = 1, MenuSpins = 1, SavedRecipes = 1, SavedMenus = 1, CustomMenus = 0, Cookbooks = 0, PlannerDaysAhead = 0, ExtraFridges = 0 });
        limits.Pro.ShouldBe(new PlanTierLimits { RecipeSpins = 9, MenuSpins = 9, SavedRecipes = 49, SavedMenus = 49, CustomMenus = 19, Cookbooks = 19, PlannerDaysAhead = 14, ExtraFridges = 1 });
        limits.Business.ShouldBe(new PlanTierLimits { RecipeSpins = null, MenuSpins = null, SavedRecipes = null, SavedMenus = null, CustomMenus = null, Cookbooks = null, PlannerDaysAhead = 366, ExtraFridges = null });
        limits.Premium.ShouldBe(new PlanTierLimits { RecipeSpins = null, MenuSpins = null, SavedRecipes = 99, SavedMenus = 99, CustomMenus = 99, Cookbooks = 99, PlannerDaysAhead = 366, ExtraFridges = 3 });
        PlanLimitsOptions.SectionName.ShouldBe("Limits");
    }

    [Theory]
    [InlineData(RoleLevel.User, 1, 1, 1, 1)]
    [InlineData(RoleLevel.Pro, 9, 9, 49, 49)]
    [InlineData(RoleLevel.Premium, null, null, 99, 99)]
    [InlineData(RoleLevel.Admin, null, null, null, null)]
    [InlineData(RoleLevel.SuperAdmin, null, null, null, null)]
    public void For_ReadsTheTierOfEachLevel(RoleLevel level, int? recipeSpins, int? menuSpins, int? savedRecipes, int? savedMenus)
    {
        var tier = new PlanLimitsOptions().For(level);

        tier.RecipeSpins.ShouldBe(recipeSpins);
        tier.MenuSpins.ShouldBe(menuSpins);
        tier.SavedRecipes.ShouldBe(savedRecipes);
        tier.SavedMenus.ShouldBe(savedMenus);
    }

    [Fact]
    public void For_Guest_HasNothing()
    {
        new PlanLimitsOptions().For(RoleLevel.None).ShouldBe(PlanTierLimits.Nothing);
        PlanTierLimits.Nothing.RecipeSpins.ShouldBe(0);
        PlanTierLimits.Nothing.SavedMenus.ShouldBe(0);
    }

    [Fact]
    public void For_AdminAndUp_IsUnlimitedWhateverIsConfigured()
    {
        var configured = new PlanLimitsOptions
        {
            Free = new PlanTierLimits { RecipeSpins = 0, MenuSpins = 0, SavedRecipes = 0, SavedMenus = 0 },
            Pro = new PlanTierLimits { RecipeSpins = 1, MenuSpins = 1, SavedRecipes = 1, SavedMenus = 1 },
        };

        configured.For(RoleLevel.Admin).ShouldBe(PlanTierLimits.Unlimited);
        configured.For(RoleLevel.SuperAdmin).ShouldBe(PlanTierLimits.Unlimited);
    }

    [Fact]
    public void A_NullValue_IsUnlimited()
    {
        var limits = new PlanLimitsOptions { Pro = new PlanTierLimits { RecipeSpins = null, SavedRecipes = null } };

        limits.For(RoleLevel.Pro).RecipeSpins.ShouldBeNull();
        limits.For(RoleLevel.Pro).SavedRecipes.ShouldBeNull();
    }

    [Fact]
    public void ANegativeValue_CountsAsZero_InEveryTier()
    {
        var limits = new PlanLimitsOptions
        {
            Free = new PlanTierLimits { RecipeSpins = -3, MenuSpins = -1, SavedRecipes = -2, SavedMenus = -9 },
            Pro = new PlanTierLimits { RecipeSpins = -5, MenuSpins = 4, SavedRecipes = -1, SavedMenus = null },
        };

        var free = limits.For(RoleLevel.User);
        free.RecipeSpins.ShouldBe(0);
        free.MenuSpins.ShouldBe(0);
        free.SavedRecipes.ShouldBe(0);
        free.SavedMenus.ShouldBe(0);

        var pro = limits.For(RoleLevel.Pro);
        pro.RecipeSpins.ShouldBe(0);
        pro.MenuSpins.ShouldBe(4);
        pro.SavedRecipes.ShouldBe(0);
        pro.SavedMenus.ShouldBeNull();
    }

    [Fact]
    public void Normalised_KeepsNullsAndRaisesNegativesOnly()
    {
        var tier = new PlanTierLimits { RecipeSpins = null, MenuSpins = -4, SavedRecipes = 2, SavedMenus = 0 }.Normalized();

        tier.ShouldBe(new PlanTierLimits { RecipeSpins = null, MenuSpins = 0, SavedRecipes = 2, SavedMenus = 0 });
    }

    [Fact]
    public void BindingFromConfiguration_ReadsTheLimitsSection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Limits:Free:RecipeSpins"] = "2",
                ["Limits:Pro:SavedRecipes"] = "7",
                ["Limits:Premium:RecipeSpins"] = "12",
            })
            .Build();

        var limits = configuration.GetSection(PlanLimitsOptions.SectionName).Get<PlanLimitsOptions>()!;

        limits.Free.RecipeSpins.ShouldBe(2);
        limits.Free.MenuSpins.ShouldBe(1, "a value missing from configuration keeps its default");
        limits.Pro.SavedRecipes.ShouldBe(7);
        limits.Pro.RecipeSpins.ShouldBe(9);
        limits.Premium.RecipeSpins.ShouldBe(12);
        limits.Premium.MenuSpins.ShouldBeNull("the Premium default is unlimited");
    }

    [Fact]
    public void Capabilities_UseTheConfiguredLimits()
    {
        var limits = new PlanLimitsOptions { Free = new PlanTierLimits { RecipeSpins = 4, MenuSpins = 4, SavedRecipes = 2, SavedMenus = 2 } };

        var free = Capabilities.For(RoleLevel.User, limits);

        free.RecipeSpinLimit.ShouldBe(4);
        free.SavedMenuLimit.ShouldBe(2);
    }
}

/// <summary>What <c>GET /plans</c> reports as each plan's limits (<see cref="PlansLimitsDto"/>).</summary>
public sealed class PlanLimitsOnThePlansResponseTests
{
    [Fact]
    public void TheDefaults_ReportFreeProPremiumAndBusiness()
    {
        var limits = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe).Limits;

        limits.Free.ShouldBe(new PlanLimitsDto(RecipeSpins: 1, MenuSpins: 1, SavedRecipes: 1, SavedMenus: 1, SnapPhotos: 0, CustomMenus: 0, Cookbooks: 0, PlannerDaysAhead: 0, ExtraFridges: 0));
        limits.Pro.ShouldBe(new PlanLimitsDto(RecipeSpins: 9, MenuSpins: 9, SavedRecipes: 49, SavedMenus: 49, SnapPhotos: 9, CustomMenus: 19, Cookbooks: 19, PlannerDaysAhead: 14, ExtraFridges: 1));
        limits.Premium.ShouldBe(new PlanLimitsDto(RecipeSpins: null, MenuSpins: null, SavedRecipes: 99, SavedMenus: 99, SnapPhotos: null, CustomMenus: 99, Cookbooks: 99, PlannerDaysAhead: 366, ExtraFridges: 3));
        limits.Business.ShouldBe(new PlanLimitsDto(RecipeSpins: null, MenuSpins: null, SavedRecipes: null, SavedMenus: null, SnapPhotos: null, CustomMenus: null, Cookbooks: null, PlannerDaysAhead: 366, ExtraFridges: null));
    }

    [Fact]
    public void SnapPhotos_IsZeroForProInTheBeta()
    {
        var beta = new SnapFridgeOptions { MinLevel = RoleLevel.Admin };

        var limits = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe, beta, new PlanLimitsOptions()).Limits;

        limits.Pro.SnapPhotos.ShouldBe(0);
        limits.Premium.SnapPhotos.ShouldBe(0);
    }

    [Fact]
    public void TheConfiguredLimits_AreReported()
    {
        var configured = new PlanLimitsOptions { Pro = new PlanTierLimits { RecipeSpins = 9, MenuSpins = 8, SavedRecipes = 7, SavedMenus = 6 } };

        GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe, null, configured).Limits.Pro
            .ShouldBe(new PlanLimitsDto(9, 8, 7, 6, 9, null, null, null, null));
    }
}
