using FridgeFork.Application.Users;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The Business plan is a property of the organization: <see cref="PlanAccessResolver"/> turns an active Business
/// membership into Premium-like features for a signed-in member, and into nothing for an expired, deactivated or
/// unlimited-null organization, a guest or staff.
/// </summary>
public sealed class PlanAccessResolverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = PlanAccessKit.Now;

    private static Task<EffectivePlan> ResolveAsync(TestCaller caller, FridgeFork.Application.Abstractions.Companies.CompanyMembership? membership) =>
        PlanAccessKit.For(caller, membership).ResolveAsync(Token);

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public async Task AnActiveBusinessMember_IsBusiness(RoleLevel level)
    {
        var plan = await ResolveAsync(TestCaller.At(level), PlanAccessKit.Business(Now.AddDays(10)));

        plan.IsBusiness.ShouldBeTrue();
        plan.Level.ShouldBe(level);
    }

    [Theory]
    [InlineData(RoleLevel.User, RoleLevel.Premium)]
    [InlineData(RoleLevel.Pro, RoleLevel.Premium)]
    [InlineData(RoleLevel.Premium, RoleLevel.Premium)]
    public async Task BusinessGivesPremiumFeatures_ButNeverLowersALevel(RoleLevel level, RoleLevel expectedFeatures)
    {
        var plan = await ResolveAsync(TestCaller.At(level), PlanAccessKit.Business(Now.AddDays(10)));

        plan.FeatureLevel.ShouldBe(expectedFeatures);
    }

    [Fact]
    public async Task AnExpiredBusinessOrganization_GivesNothing()
    {
        var plan = await ResolveAsync(TestCaller.At(RoleLevel.User), PlanAccessKit.Business(Now.AddSeconds(-1)));

        plan.IsBusiness.ShouldBeFalse();
        plan.FeatureLevel.ShouldBe(RoleLevel.User);
    }

    [Fact]
    public async Task ABusinessPlanExpiringExactlyNow_IsOver()
    {
        (await ResolveAsync(TestCaller.At(RoleLevel.Pro), PlanAccessKit.Business(Now))).IsBusiness.ShouldBeFalse();
    }

    [Fact]
    public async Task ADeactivatedOrganization_GivesNothing()
    {
        (await ResolveAsync(TestCaller.At(RoleLevel.User), PlanAccessKit.Business(Now.AddDays(10), active: false))).IsBusiness.ShouldBeFalse();
    }

    [Fact]
    public async Task ANullExpiry_GivesNothing()
    {
        (await ResolveAsync(TestCaller.At(RoleLevel.User), PlanAccessKit.Business(null))).IsBusiness.ShouldBeFalse();
    }

    [Theory]
    [InlineData(OrganizationPlan.None)]
    public async Task AnOrganizationWithoutTheBusinessPlan_GivesNothing(OrganizationPlan plan)
    {
        (await ResolveAsync(TestCaller.At(RoleLevel.User), PlanAccessKit.Business(Now.AddDays(10), plan: plan))).IsBusiness.ShouldBeFalse();
    }

    [Fact]
    public async Task NoMembership_GivesNothing()
    {
        (await ResolveAsync(TestCaller.At(RoleLevel.Pro), null)).IsBusiness.ShouldBeFalse();
    }

    [Fact]
    public async Task AGuest_IsNeverBusiness()
    {
        (await ResolveAsync(TestCaller.Guest, PlanAccessKit.Business(Now.AddDays(10)))).IsBusiness.ShouldBeFalse();
    }

    [Theory]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task Staff_KeepTheirOwnLevel(RoleLevel level)
    {
        var plan = await ResolveAsync(TestCaller.At(level), PlanAccessKit.Business(Now.AddDays(10)));

        plan.IsBusiness.ShouldBeFalse();
        plan.FeatureLevel.ShouldBe(level);
    }

    [Fact]
    public async Task TheAnswer_IsResolvedOncePerRequest()
    {
        var caller = TestCaller.At(RoleLevel.User);
        var resolver = PlanAccessKit.For(caller, PlanAccessKit.Business(Now.AddDays(10)));

        var first = await resolver.ResolveAsync(Token);
        var second = await resolver.ResolveAsync(Token);

        second.ShouldBeSameAs(first);
    }

    [Theory]
    [InlineData(null, false)]
    public void TheCompanyAdminContext_FollowsTheSameRule(object? _, bool expected)
    {
        BusinessAccess.IsActive((FridgeFork.Application.Abstractions.Companies.CompanyAdminContext?)null, Now).ShouldBe(expected);
        BusinessAccess.IsActive(new FridgeFork.Application.Abstractions.Companies.CompanyAdminContext(Guid.NewGuid(), "Kitchens", true, OrganizationPlan.Business, 3, Now.AddDays(1)), Now).ShouldBeTrue();
        BusinessAccess.IsActive(new FridgeFork.Application.Abstractions.Companies.CompanyAdminContext(Guid.NewGuid(), "Kitchens", false, OrganizationPlan.Business, 3, Now.AddDays(1)), Now).ShouldBeFalse();
        BusinessAccess.IsActive(new FridgeFork.Application.Abstractions.Companies.CompanyAdminContext(Guid.NewGuid(), "Kitchens", true, OrganizationPlan.Business, 3, null), Now).ShouldBeFalse();
    }
}
