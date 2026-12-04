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
    /// <c>ShoppingBasket:Enabled</c> (default true). False: <c>canUseSmartBasket</c> is false for everyone and the
    /// <c>/me/shopping-basket</c> endpoints answer 403 <c>feature-disabled</c>. The admin retailer endpoints keep working.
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

/// <summary>The caller of a <c>/me/shopping-basket</c> use case, after <see cref="ShoppingBasketAccess.RequireAsync"/>.</summary>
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

    /// <summary>True when <paramref name="level"/> may use the Smart Shopping Basket while it is on.</summary>
    public static bool CanUse(RoleLevel level, ShoppingBasketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Enabled && level >= RequiredLevel;
    }

    /// <summary>
    /// The caller's id when they may use the basket. Guests: 401. Feature off: 403 <c>feature-disabled</c>. Below Pro:
    /// 403 <c>feature-requires-pro</c>.
    /// </summary>
    public static Guid Require(ICurrentUser caller, ShoppingBasketOptions options)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(options);
        var userId = caller.RequireSignedIn();
        if (!options.Enabled)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureDisabled, "The Smart Shopping Basket is switched off.");
        }

        if (!caller.IsAtLeast(RequiredLevel))
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureRequiresPro, "The Smart Shopping Basket needs a Pro plan or above.");
        }

        return userId;
    }

    /// <summary>
    /// <see cref="Require"/>, then the caller's shopper facts (one query) and their viewer: the organization id is passed
    /// on only while the organization is active. 404 when the account no longer exists.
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
