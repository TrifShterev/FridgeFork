using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Application.Features;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Features;

namespace FridgeFork.Application.Tests.Features;

/// <summary>The feature switch resolution: company override (active) -> global row -> configuration (plan section 11).</summary>
public sealed class FeatureAvailabilityTests
{
    private static readonly Guid Org = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private const string Key = FeatureKeys.SmartBasket;

    private sealed class FakeStore(bool? global = null, bool? organization = null, DateTime? updatedAt = null) : IFeatureSwitchStore
    {
        public int GlobalReads { get; private set; }

        public int OrganizationReads { get; private set; }

        public Task<bool?> GetGlobalAsync(string key, CancellationToken cancellationToken) => Task.FromResult(global);

        public Task<FeatureSwitchRecord?> GetGlobalRecordAsync(string key, CancellationToken cancellationToken)
        {
            GlobalReads++;
            return Task.FromResult(global is { } enabled ? new FeatureSwitchRecord(key, enabled, updatedAt) : null);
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

    private static FeatureAvailability Make(FakeStore store, bool config) => new(store, new ShoppingBasketOptions { Enabled = config });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoRows_FollowsTheConfiguration(bool config)
    {
        var features = Make(new FakeStore(), config);

        (await features.IsEnabledForAsync(Key, null, false, TestContext.Current.CancellationToken)).ShouldBe(config);
        (await features.IsEnabledForAsync(Key, Org, true, TestContext.Current.CancellationToken)).ShouldBe(config);
        var global = await features.GetGlobalAsync(Key, TestContext.Current.CancellationToken);
        global.Source.ShouldBe(FeatureSource.Configuration);
        global.Enabled.ShouldBe(config);
        global.UpdatedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AGlobalRow_BeatsTheConfiguration(bool row, bool config)
    {
        var stamp = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        var features = Make(new FakeStore(global: row, updatedAt: stamp), config);

        (await features.IsEnabledForAsync(Key, null, false, TestContext.Current.CancellationToken)).ShouldBe(row);
        var global = await features.GetGlobalAsync(Key, TestContext.Current.CancellationToken);
        global.Source.ShouldBe(FeatureSource.Admin);
        global.Enabled.ShouldBe(row);
        global.UpdatedAt.ShouldBe(stamp);
    }

    // global row, config, override, org active, expected
    [Theory]
    [InlineData(false, true, true, true, true)]    // on beats global off
    [InlineData(true, false, false, true, false)]  // off beats global on
    [InlineData(null, false, true, true, true)]    // on beats config off (no row)
    [InlineData(null, true, false, true, false)]   // off beats config on (no row)
    [InlineData(false, false, true, false, false)] // deactivated org: override on ignored
    [InlineData(true, true, false, false, true)]   // deactivated org: override off ignored
    [InlineData(true, false, null, true, true)]    // inherit: global
    [InlineData(false, true, null, true, false)]   // inherit: global beats config
    public async Task AnOrganizationOverride_AppliesOnlyWhileTheOrganizationIsActive(bool? row, bool config, bool? over, bool active, bool expected)
    {
        var features = Make(new FakeStore(row, over), config);

        (await features.IsEnabledForAsync(Key, Org, active, TestContext.Current.CancellationToken)).ShouldBe(expected);
    }

    [Fact]
    public async Task NoCompany_SkipsTheOverrideLookup_AndUsesTheGlobal()
    {
        var store = new FakeStore(global: false, organization: true);
        var features = Make(store, config: true);

        (await features.IsEnabledForAsync(Key, null, true, TestContext.Current.CancellationToken)).ShouldBeFalse();
        store.OrganizationReads.ShouldBe(0);
    }

    [Fact]
    public async Task ADeactivatedCompany_DoesNotEvenReadItsOverride()
    {
        var store = new FakeStore(global: true, organization: false);
        var features = Make(store, config: false);

        (await features.IsEnabledForAsync(Key, Org, false, TestContext.Current.CancellationToken)).ShouldBeTrue();
        store.OrganizationReads.ShouldBe(0);
    }

    [Fact]
    public async Task EachValueIsReadOncePerScope()
    {
        var store = new FakeStore(global: true, organization: null);
        var features = Make(store, config: false);

        for (var i = 0; i < 3; i++)
        {
            await features.IsEnabledForAsync(Key, Org, true, TestContext.Current.CancellationToken);
            await features.GetGlobalAsync(Key, TestContext.Current.CancellationToken);
        }

        store.GlobalReads.ShouldBe(1);
        store.OrganizationReads.ShouldBe(1);
    }

    [Fact]
    public async Task AGuestAndAMissingAccount_UseTheGlobal()
    {
        var features = Make(new FakeStore(global: true), config: false);

        (await features.IsEnabledForAsync(Key, null, false, TestContext.Current.CancellationToken)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(OrganizationFeatureMode.On, true)]
    [InlineData(OrganizationFeatureMode.Off, false)]
    [InlineData(OrganizationFeatureMode.Inherit, null)]
    public void ModeAndOverride_RoundTrip(OrganizationFeatureMode mode, bool? stored)
    {
        mode.ToOverride().ShouldBe(stored);
        FeatureAvailabilityExtensions.ToMode(stored).ShouldBe(mode);
    }

    [Theory]
    [InlineData("smart-basket", true)]
    [InlineData("Smart-Basket", false)]
    [InlineData("other", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyKnownKeysAreSwitchable(string? key, bool known) => FeatureSwitchKeys.IsKnown(key).ShouldBe(known);
}
