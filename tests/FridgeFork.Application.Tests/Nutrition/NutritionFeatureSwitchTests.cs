using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Application.Features;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Features;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>The <c>nutrition</c> feature switch: resolution, <see cref="NutritionAccess"/> and <c>canSeeNutrition</c> (plan 7.1, 11).</summary>
public sealed class NutritionFeatureSwitchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Guid Org = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid UserId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private sealed class Store(bool? global = null, bool? organization = null) : IFeatureSwitchStore
    {
        public int OrganizationReads { get; private set; }

        public int GlobalReads { get; private set; }

        public Task<bool?> GetGlobalAsync(string key, CancellationToken cancellationToken) => Task.FromResult(global);

        public Task<FeatureSwitchRecord?> GetGlobalRecordAsync(string key, CancellationToken cancellationToken)
        {
            GlobalReads++;
            return Task.FromResult(global is { } enabled ? new FeatureSwitchRecord(key, enabled, null) : null);
        }

        public Task SetGlobalAsync(string key, bool enabled, Guid actorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool?> GetOrganizationOverrideAsync(Guid organizationId, string key, CancellationToken cancellationToken)
        {
            OrganizationReads++;
            return Task.FromResult(organization);
        }

        public Task<IReadOnlyList<OrganizationFeatureOverrideRecord>> ListOrganizationOverridesAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> SetOrganizationOverrideAsync(Guid organizationId, string key, bool? enabled, Guid actorId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Caller(params string[] roles) : ICurrentUser
    {
        public bool IsAuthenticated => roles.Length > 0;

        public Guid? UserId { get; } = roles.Length > 0 ? NutritionFeatureSwitchTests.UserId : null;

        public Guid? SessionId => null;

        public bool IsInRole(string role) => roles.Contains(role);

        public bool HasMultiFactor => true;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    private sealed class Directory(bool? active) : ICompanyDirectory
    {
        public int Reads { get; private set; }

        public Task<CompanyAdminContext?> GetCompanyAdminContextAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CompanyMembership?> OrganizationOfAsync(Guid userId, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(active is { } a ? new CompanyMembership(Org, "Kitchen", a, false) : null);
        }

        public Task<bool> ShareOrganizationAsync(Guid viewerId, Guid authorId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static FeatureAvailability Features(Store store, bool config) =>
        new(store, new ShoppingBasketOptions(), new NutritionOptions { Enabled = config });

    [Fact]
    public async Task TheSwitch_IsOffByDefault()
    {
        new NutritionOptions().Enabled.ShouldBeFalse();
        var features = Features(new Store(), config: false);

        (await features.GetGlobalAsync(NutritionFeature.Key, Token)).Enabled.ShouldBeFalse();
        (await features.IsEnabledForAsync(NutritionFeature.Key, null, false, Token)).ShouldBeFalse();
        FeatureSwitchKeys.IsKnown(NutritionFeature.Key).ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public async Task TheGlobalRow_BeatsTheConfiguration(bool row, bool config, bool expected)
    {
        var features = Features(new Store(global: row), config);

        (await features.GetGlobalAsync(NutritionFeature.Key, Token)).Enabled.ShouldBe(expected);
    }

    [Fact]
    public async Task TheConfiguration_AppliesUntilAnAdminSaves() =>
        (await Features(new Store(), config: true).GetGlobalAsync(NutritionFeature.Key, Token)).Source.ShouldBe(FeatureSource.Configuration);

    [Theory]
    [InlineData(true, false, true, true)]    // company on, global off -> on
    [InlineData(false, true, true, false)]   // company off, global on -> off
    [InlineData(true, false, false, false)]  // deactivated company: override ignored, global off
    [InlineData(false, true, false, true)]   // deactivated company: override ignored, global on
    public async Task ACompanyOverride_AppliesOnlyWhileTheCompanyIsActive(bool over, bool global, bool active, bool expected)
    {
        var features = Features(new Store(global: global, organization: over), config: false);

        (await features.IsEnabledForAsync(NutritionFeature.Key, Org, active, Token)).ShouldBe(expected);
    }

    [Fact]
    public async Task Access_Guest_UsesTheGlobalValue_AndNeverReadsTheDirectory()
    {
        var directory = new Directory(true);
        var access = new NutritionAccess(new Caller(), Features(new Store(global: true, organization: false), false), directory);

        (await access.IsShownAsync(Token)).ShouldBeTrue();
        directory.Reads.ShouldBe(0);
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, false)]
    public async Task Access_SignedIn_AppliesTheCompanyOverride(bool over, bool global, bool active, bool expected)
    {
        var access = new NutritionAccess(new Caller(Roles.User), Features(new Store(global: global, organization: over), false), new Directory(active));

        (await access.IsShownAsync(Token)).ShouldBe(expected);
    }

    [Fact]
    public async Task Access_SignedInWithoutACompany_UsesTheGlobalValue()
    {
        var access = new NutritionAccess(new Caller(Roles.User), Features(new Store(global: true), false), new Directory(null));

        (await access.IsShownAsync(Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task Browse_UsesTheGlobalValueOnly_EvenWhenTheCompanyOverrides()
    {
        var access = new NutritionAccess(new Caller(Roles.User), Features(new Store(global: false, organization: true), false), new Directory(true));

        (await access.IsShownAsync(Token)).ShouldBeTrue();
        (await access.IsShownToEveryoneAsync(Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task Access_ReadsEachValueOncePerRequest()
    {
        var store = new Store(global: true, organization: true);
        var directory = new Directory(true);
        var access = new NutritionAccess(new Caller(Roles.User), Features(store, false), directory);

        await access.IsShownAsync(Token);
        await access.IsShownAsync(Token);
        await access.IsShownToEveryoneAsync(Token);
        await access.IsShownToEveryoneAsync(Token);

        directory.Reads.ShouldBe(1);
        store.OrganizationReads.ShouldBe(1);
        store.GlobalReads.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Access_WithoutTheFeatureService_FollowsTheConfiguration(bool config)
    {
        var access = new NutritionAccess(new Caller(Roles.User), null, null, new NutritionOptions { Enabled = config });

        (await access.IsShownAsync(Token)).ShouldBe(config);
        (await access.IsShownToEveryoneAsync(Token)).ShouldBe(config);
        (await new NutritionAccess(new Caller()).IsShownAsync(Token)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { Roles.User }, false)]
    [InlineData(new[] { Roles.Admin }, true)]
    public void SeesHidden_IsAdminAndAbove(string[] roles, bool expected) =>
        new NutritionAccess(new Caller(roles)).SeesHidden.ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    public void CanSeeNutrition_IsInTheCapabilities_AndFollowsTheSwitch_ForEveryLevel(RoleLevel level)
    {
        Capabilities.For(level).CanSeeNutrition.ShouldBeFalse();
        Capabilities.For(level, nutritionEnabled: true).CanSeeNutrition.ShouldBeTrue();
    }

    [Fact]
    public async Task NutritionFor_UsesTheAccountsActiveOrganization()
    {
        var features = Features(new Store(global: false, organization: true), false);
        var member = Account(Org, active: true);

        (await features.NutritionForAsync(member, Token)).ShouldBeTrue();
        (await Features(new Store(global: false, organization: true), false).NutritionForAsync(Account(Org, false), Token)).ShouldBeFalse();
        (await Features(new Store(global: true), false).NutritionForAsync(Account(null, false), Token)).ShouldBeTrue();
        (await ((IFeatureAvailability?)null).NutritionForAsync(member, Token)).ShouldBeFalse();
    }

    private static UserAccount Account(Guid? org, bool active) =>
        new(UserId, "u@example.com", null, [Roles.User], false, false, null, OrganizationId: org, OrganizationActive: active);
}
