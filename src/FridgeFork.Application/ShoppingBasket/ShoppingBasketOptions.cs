using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.ShoppingBasket;

/// <summary>
/// The <c>ShoppingBasket</c> configuration section (Smart Shopping Basket, docs/smart-shopping-basket-plan.md §6).
/// Registered as a singleton by the API (bound lazily from configuration), with these defaults when the section is
/// missing. Nothing in it touches the database.
/// </summary>
public sealed record ShoppingBasketOptions
{
    public const string SectionName = "ShoppingBasket";

    /// <summary>
    /// <c>ShoppingBasket:Enabled</c>: the <b>fallback</b> of the global switch, used only until an Admin saves the global
    /// switch (Admin → Feature switches, <c>/admin/features/smart-basket</c>); from then on the saved value wins, and a
    /// company override wins over both (see <see cref="Features.IFeatureAvailability"/>). <c>false</c> in
    /// <c>appsettings.json</c> (the feature ships off), <c>true</c> in the Testing profile; the class default (true) only
    /// applies when the section is missing. When the caller's effective value is off, <c>canUseSmartBasket</c> and
    /// <c>smartBasketEnabled</c> are false and the <c>/me/shopping-basket</c> endpoints answer 403 <c>feature-disabled</c>.
    /// The admin retailer and shop-hint endpoints keep working.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// <c>ShoppingBasket:AllowedHostSuffixes</c>: the hosts retailer URLs may point to (defence in depth against a
    /// look-alike domain). A host passes when it equals a suffix or ends with <c>.</c> + suffix, case-insensitively. Each
    /// entry may itself hold several suffixes separated by <c>;</c> or <c>,</c> (handy in one environment variable).
    /// Empty: any https host is allowed.
    /// </summary>
    public IReadOnlyList<string> AllowedHostSuffixes { get; init; } = [];

    /// <summary>The normalised suffixes (trimmed, lower-case, no leading dot, no empties).</summary>
    public IReadOnlyList<string> HostSuffixes() =>
        [.. AllowedHostSuffixes
            .Where(entry => entry is not null)
            .SelectMany(entry => entry.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(suffix => suffix.TrimStart('.').ToLowerInvariant())
            .Where(suffix => suffix.Length > 0)
            .Distinct(StringComparer.Ordinal)];
}

/// <summary>The caller of a <c>/me/shopping-basket</c> use case, after <see cref="ShoppingBasketAccess.RequireAsync(ICurrentUser, Features.IFeatureAvailability, IRetailerStore, CancellationToken)"/>.</summary>
/// <param name="UserId">The caller (from the access token).</param>
/// <param name="Viewer">Who looks at the retailer list: the caller and their organization when it is <b>active</b>.</param>
/// <param name="Shopper">The caller's country, organization and organization country.</param>
public sealed record ShopperContext(Guid UserId, RetailerViewer Viewer, ShopperRecord Shopper);

/// <summary>
/// The access check and the visibility viewer every <c>/me/shopping-basket</c> handler uses (plan §6, "Visibility rule").
/// The rule itself (enabled, public or granted to the user or the active organization) is applied in SQL by
/// <see cref="IRetailerStore"/>'s <c>*Visible*</c> reads; this class decides <b>who</b> the viewer is, re-reading the
/// organization's state on every request, so a deactivated organization or a revoked grant takes effect at once.
/// </summary>
public static class ShoppingBasketAccess
{
    /// <summary>The level the Smart Shopping Basket needs (decision T1).</summary>
    public const RoleLevel RequiredLevel = RoleLevel.Pro;

    /// <summary>
    /// True when <paramref name="level"/> may use the Smart Shopping Basket: <paramref name="enabled"/> is the caller's
    /// <b>effective</b> switch (<see cref="Features.IFeatureAvailability"/>), and the plan is Pro or above.
    /// </summary>
    public static bool CanUse(RoleLevel level, bool enabled) => enabled && level >= RequiredLevel;

    /// <summary><see cref="CanUse(RoleLevel, bool)"/> with the configuration value as the switch (no saved switch).</summary>
    public static bool CanUse(RoleLevel level, ShoppingBasketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CanUse(level, options.Enabled);
    }

    /// <summary>
    /// The caller's id when they may use the basket. Guests: 401. Switched off for the caller (<paramref name="enabled"/>
    /// false): 403 <c>feature-disabled</c>, whatever the plan. Below Pro: 403 <c>feature-requires-pro</c>.
    /// </summary>
    public static Guid Require(ICurrentUser caller, bool enabled) => Require(caller, enabled, featureLevel: null);

    /// <summary>
    /// <see cref="Require(ICurrentUser, bool)"/> with the caller's plan level already resolved (<paramref name="featureLevel"/>:
    /// <c>EffectivePlan.FeatureLevel</c>, Premium for a Business account); null checks the token level.
    /// </summary>
    public static Guid Require(ICurrentUser caller, bool enabled, RoleLevel? featureLevel)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var userId = caller.RequireSignedIn();
        if (!enabled)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureDisabled, "The Smart Shopping Basket is switched off.");
        }

        if (!(featureLevel is { } level ? level >= RequiredLevel : caller.IsAtLeast(RequiredLevel)))
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureRequiresPro, "The Smart Shopping Basket needs a Pro plan or above.");
        }

        return userId;
    }

    /// <summary><see cref="Require(ICurrentUser, bool)"/> with the configuration value as the switch (no saved switch).</summary>
    public static Guid Require(ICurrentUser caller, ShoppingBasketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Require(caller, options.Enabled);
    }

    /// <summary>
    /// The access check every <c>/me/shopping-basket</c> handler runs. Guests: 401. Then the caller's shopper facts (one
    /// query; 404 when the account no longer exists), then the caller's <b>effective</b> switch from
    /// <paramref name="features"/> (their active organization's override, else the global switch, else
    /// <c>ShoppingBasket:Enabled</c>): off → 403 <c>feature-disabled</c>; below Pro → 403 <c>feature-requires-pro</c>.
    /// The viewer carries the organization id only while the organization is active.
    /// </summary>
    public static Task<ShopperContext> RequireAsync(
        ICurrentUser caller,
        Features.IFeatureAvailability features,
        IRetailerStore retailers,
        CancellationToken cancellationToken) =>
        RequireAsync(caller, features, retailers, plans: null, cancellationToken);

    /// <summary>
    /// <see cref="RequireAsync(ICurrentUser, Features.IFeatureAvailability, IRetailerStore, CancellationToken)"/> with the plan
    /// check on the caller's effective plan (<paramref name="plans"/>), so a Business account (Premium features) may shop
    /// whatever its own plan. Without a resolver only the token level counts.
    /// </summary>
    public static async Task<ShopperContext> RequireAsync(
        ICurrentUser caller,
        Features.IFeatureAvailability features,
        IRetailerStore retailers,
        Users.PlanAccessResolver? plans,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(retailers);
        var signedIn = caller.RequireSignedIn();
        var shopper = await retailers.GetShopperAsync(signedIn, cancellationToken)
            ?? throw new EntityNotFoundException("User", signedIn.ToString());
        var enabled = await features.IsEnabledForAsync(
            Domain.Features.FeatureKeys.SmartBasket, shopper.OrganizationId, shopper.OrganizationActive, cancellationToken);
        RoleLevel? featureLevel = plans is null ? null : (await plans.ResolveAsync(cancellationToken)).FeatureLevel;
        var userId = Require(caller, enabled, featureLevel);
        return new ShopperContext(userId, ViewerOf(userId, shopper), shopper);
    }

    /// <summary>
    /// <see cref="Require(ICurrentUser, ShoppingBasketOptions)"/> (the configuration value as the switch), then the
    /// caller's shopper facts and viewer. The handlers use the <see cref="Features.IFeatureAvailability"/> overload.
    /// </summary>
    public static async Task<ShopperContext> RequireAsync(
        ICurrentUser caller,
        ShoppingBasketOptions options,
        IRetailerStore retailers,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retailers);
        var userId = Require(caller, options);
        var shopper = await retailers.GetShopperAsync(userId, cancellationToken)
            ?? throw new EntityNotFoundException("User", userId.ToString());
        return new ShopperContext(userId, ViewerOf(userId, shopper), shopper);
    }

    /// <summary>The viewer of <paramref name="userId"/>: organization grants apply only while the organization is active.</summary>
    public static RetailerViewer ViewerOf(Guid userId, ShopperRecord shopper)
    {
        ArgumentNullException.ThrowIfNull(shopper);
        return new RetailerViewer(userId, shopper.OrganizationActive ? shopper.OrganizationId : null);
    }

    /// <summary>
    /// The country to pre-select (plan §6, "Default country"): <paramref name="requested"/> (<c>?country=</c>) as given;
    /// otherwise the first of the user's <c>CountryCode</c>, the organization's country and the UI language
    /// (<c>fi</c> → FI, <c>bg</c> → BG) that is in <paramref name="available"/> (countries with at least one retailer
    /// visible to the caller); otherwise null (the user picks one).
    /// </summary>
    /// <param name="requested">The upper-case <c>?country=</c>, or null.</param>
    /// <param name="shopper">The caller's facts.</param>
    /// <param name="uiLanguage">The language the request named explicitly (<c>?lang=</c> / <c>Accept-Language</c>), or null.</param>
    /// <param name="available">The countries offered.</param>
    public static string? DefaultCountry(string? requested, ShopperRecord shopper, Language? uiLanguage, IReadOnlyCollection<string> available)
    {
        ArgumentNullException.ThrowIfNull(shopper);
        ArgumentNullException.ThrowIfNull(available);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim().ToUpperInvariant();
        }

        string? fromLanguage = uiLanguage switch
        {
            Language.Fi => "FI",
            Language.Bg => "BG",
            _ => null,
        };

        foreach (var candidate in new[] { shopper.CountryCode, shopper.OrganizationCountryCode, fromLanguage })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var code = candidate.Trim().ToUpperInvariant();
            if (available.Contains(code, StringComparer.Ordinal))
            {
                return code;
            }
        }

        return null;
    }
}
