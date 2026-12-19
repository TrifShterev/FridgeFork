using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Features;

namespace FridgeFork.Application.Features;

/// <summary>
/// The features an Admin can switch (docs/smart-shopping-basket-plan.md §11). A key outside this list is rejected by
/// every validator: adding a feature means adding its key here and its configuration fallback in
/// <see cref="FeatureAvailability"/>.
/// </summary>
public static class FeatureSwitchKeys
{
    /// <summary>Every switchable key, in a stable order.</summary>
    public static IReadOnlyList<string> All { get; } = [FeatureKeys.SmartBasket, Nutrition.NutritionFeature.Key];

    /// <summary>True when <paramref name="key"/> is a switchable feature (exact, case-sensitive).</summary>
    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}

/// <summary>Where a feature's global value comes from. On the wire: <c>admin</c> or <c>configuration</c>.</summary>
public enum FeatureSource
{
    /// <summary>An Admin saved the global switch (a <c>FeatureSwitches</c> row exists).</summary>
    Admin = 0,

    /// <summary>No Admin has saved it yet: the configuration fallback applies (e.g. <c>ShoppingBasket:Enabled</c>).</summary>
    Configuration = 1,
}

/// <summary>A company's setting for a feature. On the wire: <c>inherit</c>, <c>on</c>, <c>off</c>.</summary>
public enum OrganizationFeatureMode
{
    /// <summary>Follow the global switch (no override row).</summary>
    Inherit = 0,

    /// <summary>Always on for the company's members, whatever the global switch says.</summary>
    On = 1,

    /// <summary>Always off for the company's members, whatever the global switch says.</summary>
    Off = 2,
}

/// <summary>A feature's global value and where it comes from.</summary>
/// <param name="Enabled">The effective global value.</param>
/// <param name="Source">The saved switch (<c>admin</c>) or the configuration fallback.</param>
/// <param name="UpdatedAt">When the switch was last saved (UTC), when known; null for <see cref="FeatureSource.Configuration"/>.</param>
public sealed record FeatureGlobalState(bool Enabled, FeatureSource Source, DateTime? UpdatedAt);

/// <summary>
/// Whether a feature is on for a caller. Resolution (first match wins):
/// <list type="number">
/// <item>the override of the caller's organization, while the organization is <b>active</b> (a deactivated company's
/// override is ignored and its members follow the global switch);</item>
/// <item>the global switch saved by an Admin;</item>
/// <item>the configuration fallback (<c>ShoppingBasket:Enabled</c> for <see cref="FeatureKeys.SmartBasket"/>,
/// <c>Nutrition:Enabled</c> for <see cref="Nutrition.NutritionFeature.Key"/>).</item>
/// </list>
/// Guests and users without a company skip step 1. Plan rules (e.g. Pro and above) are applied by the feature, on top.
/// Scoped: each value is read at most once per request (at most two small queries per feature); nothing is cached
/// across requests, so a change applies on the next request on every instance. Nothing is read at start-up.
/// </summary>
public interface IFeatureAvailability
{
    /// <summary>The global value (Admin switch, else configuration). What guests and users without a company get.</summary>
    Task<FeatureGlobalState> GetGlobalAsync(string key, CancellationToken cancellationToken);

    /// <summary>The effective value for a member of <paramref name="organizationId"/> (null: no company).</summary>
    /// <param name="key">The feature key.</param>
    /// <param name="organizationId">The caller's organization, or null.</param>
    /// <param name="organizationActive">False when the organization is deactivated: its override is ignored.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> IsEnabledForAsync(string key, Guid? organizationId, bool organizationActive, CancellationToken cancellationToken);

    /// <summary>The configuration fallback of <paramref name="key"/> (used until an Admin saves the global switch).</summary>
    bool ConfigurationDefault(string key);
}

/// <summary>The request-scoped <see cref="IFeatureAvailability"/> over <see cref="IFeatureSwitchStore"/>.</summary>
public sealed class FeatureAvailability(
    IFeatureSwitchStore store,
    ShoppingBasketOptions shoppingBasket,
    Nutrition.NutritionOptions? nutrition = null) : IFeatureAvailability
{
    private readonly Dictionary<string, FeatureGlobalState> _globals = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Key, Guid OrganizationId), bool?> _overrides = [];

    public bool ConfigurationDefault(string key) => key switch
    {
        FeatureKeys.SmartBasket => shoppingBasket.Enabled,
        Nutrition.NutritionFeature.Key => nutrition?.Enabled ?? false,
        _ => false,
    };

    public async Task<FeatureGlobalState> GetGlobalAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (_globals.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var saved = await store.GetGlobalRecordAsync(key, cancellationToken);
        var state = saved is null
            ? new FeatureGlobalState(ConfigurationDefault(key), FeatureSource.Configuration, null)
            : new FeatureGlobalState(saved.Enabled, FeatureSource.Admin, saved.UpdatedAt);
        _globals[key] = state;
        return state;
    }

    public async Task<bool> IsEnabledForAsync(string key, Guid? organizationId, bool organizationActive, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (organizationId is { } orgId && organizationActive)
        {
            if (!_overrides.TryGetValue((key, orgId), out var mode))
            {
                mode = await store.GetOrganizationOverrideAsync(orgId, key, cancellationToken);
                _overrides[(key, orgId)] = mode;
            }

            if (mode is { } overridden)
            {
                return overridden;
            }
        }

        return (await GetGlobalAsync(key, cancellationToken)).Enabled;
    }
}

/// <summary>Shortcuts over <see cref="IFeatureAvailability"/>.</summary>
public static class FeatureAvailabilityExtensions
{
    /// <summary>
    /// Whether the Smart Shopping Basket is switched on for <paramref name="account"/> (its organization's override while
    /// active, else global, else configuration); null when no <see cref="IFeatureAvailability"/> is available (the
    /// capability matrix then uses <see cref="ShoppingBasketOptions.Enabled"/>).
    /// </summary>
    public static async Task<bool?> SmartBasketForAsync(this IFeatureAvailability? features, UserAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return features is null
            ? null
            : await features.IsEnabledForAsync(FeatureKeys.SmartBasket, account.OrganizationId, account.OrganizationActive, cancellationToken);
    }

    /// <summary>
    /// Whether public nutrition (the <c>nutrition</c> switch) is on for <paramref name="account"/>: its active organization's
    /// override, else global, else <c>Nutrition:Enabled</c>; false when no <see cref="IFeatureAvailability"/> is available.
    /// </summary>
    public static async Task<bool> NutritionForAsync(this IFeatureAvailability? features, UserAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return features is not null
            && await features.IsEnabledForAsync(Nutrition.NutritionFeature.Key, account.OrganizationId, account.OrganizationActive, cancellationToken);
    }

    /// <summary>The wire mode of an override value (null = inherit).</summary>
    public static OrganizationFeatureMode ToMode(bool? enabled) => enabled switch
    {
        true => OrganizationFeatureMode.On,
        false => OrganizationFeatureMode.Off,
        null => OrganizationFeatureMode.Inherit,
    };

    /// <summary>The stored override value of a mode (null = delete the row, follow global).</summary>
    public static bool? ToOverride(this OrganizationFeatureMode mode) => mode switch
    {
        OrganizationFeatureMode.On => true,
        OrganizationFeatureMode.Off => false,
        _ => null,
    };
}
