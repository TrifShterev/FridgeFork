using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.ShoppingBasket;

/// <summary>
/// The URL rules of a retailer row (plan §6, "Template validation"), shared by the admin validator (write time) and
/// <see cref="RetailerLinkBuilder"/> (read time), so a row that slipped past one is still refused by the other. Pure.
/// <list type="bullet">
/// <item><c>HomeUrl</c>: absolute <c>https</c>, no credentials, no fragment, at most 300 characters.</item>
/// <item>Search and product templates: <c>https</c> on the <b>same host and port</b> as <c>HomeUrl</c>, exactly one
/// <see cref="Placeholder"/> in the query or in the last path segment, no other braces, no credentials, no fragment, no
/// whitespace, at most 300 characters.</item>
/// <item>Every host must pass the allowlist (<see cref="ShoppingBasketOptions.AllowedHostSuffixes"/>; empty = any).</item>
/// </list>
/// </summary>
public static class RetailerUrlRules
{
    /// <summary>Where the escaped search term goes.</summary>
    public const string Placeholder = "{q}";

    /// <summary>The column size of every retailer URL.</summary>
    public const int MaxUrlLength = 300;

    /// <summary>The home URL as a <see cref="Uri"/> when it is a valid absolute https URL (host not yet checked against the allowlist).</summary>
    public static bool TryParseHome(string? url, out Uri? home)
    {
        home = null;
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength || url.Any(char.IsWhiteSpace) || url.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || string.IsNullOrEmpty(parsed.Host)
            || url.Contains('{', StringComparison.Ordinal)
            || url.Contains('}', StringComparison.Ordinal))
        {
            return false;
        }

        home = parsed;
        return true;
    }

    /// <summary>True when <paramref name="host"/> passes the allowlist <paramref name="suffixes"/> (normalised; empty = any host).</summary>
    public static bool IsHostAllowed(string host, IReadOnlyList<string> suffixes)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(suffixes);
        if (suffixes.Count == 0)
        {
            return true;
        }

        var lower = host.ToLowerInvariant();
        return suffixes.Any(suffix =>
            string.Equals(lower, suffix, StringComparison.Ordinal) || lower.EndsWith("." + suffix, StringComparison.Ordinal));
    }

    /// <summary>True when <paramref name="template"/> is a valid search or product template for <paramref name="home"/> (see the class rules; the allowlist is the home's).</summary>
    public static bool IsValidTemplate(string? template, Uri home)
    {
        ArgumentNullException.ThrowIfNull(home);
        if (string.IsNullOrWhiteSpace(template) || template.Length > MaxUrlLength || template.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var at = template.IndexOf(Placeholder, StringComparison.Ordinal);
        if (at < 0 || template.IndexOf(Placeholder, at + Placeholder.Length, StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        var rest = template.Remove(at, Placeholder.Length);
        if (rest.Contains('{', StringComparison.Ordinal) || rest.Contains('}', StringComparison.Ordinal) || template.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        // The placeholder must sit in the path or the query, never in the scheme or the authority.
        const string scheme = "https://";
        if (!template.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var pathStart = template.IndexOf('/', scheme.Length);
        if (pathStart < 0 || at <= pathStart)
        {
            return false;
        }

        // In the query, or else in the last path segment: no '/' between the placeholder and the end of the path.
        var query = template.IndexOf('?', StringComparison.Ordinal);
        var inQuery = query >= 0 && at > query;
        if (!inQuery)
        {
            var pathEnd = query >= 0 ? query : template.Length;
            if (template.IndexOf('/', at, pathEnd - at) >= 0)
            {
                return false;
            }
        }

        var sample = template.Replace(Placeholder, "x", StringComparison.Ordinal);
        return Uri.TryCreate(sample, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(parsed.UserInfo)
            && string.IsNullOrEmpty(parsed.Fragment)
            && string.Equals(parsed.Host, home.Host, StringComparison.OrdinalIgnoreCase)
            && parsed.Port == home.Port;
    }
}

/// <summary>
/// Builds the handoff links of a retailer (plan §6). Pure: puts <see cref="Uri.EscapeDataString(string)"/> of the term into the
/// admin-validated template, and returns a link only when it is <c>https</c> on the host of the retailer's
/// <c>HomeUrl</c> and that host passes the allowlist; a bad template or home URL drops the link (null). Never takes a URL
/// from the client.
/// </summary>
public static class RetailerLinkBuilder
{
    /// <summary>The search link for <paramref name="term"/>, or null when the retailer's URLs fail <see cref="RetailerUrlRules"/>.</summary>
    public static string? Search(RetailerRecord retailer, string term, IReadOnlyList<string> allowedHostSuffixes)
    {
        ArgumentNullException.ThrowIfNull(retailer);
        return Build(retailer.HomeUrl, retailer.SearchUrlTemplate, term, allowedHostSuffixes);
    }

    /// <summary>
    /// The retailer's search template (exactly one <see cref="RetailerUrlRules.Placeholder"/>) when it passes the same
    /// checks as <see cref="Search"/>, so the client can put a user-edited term into it; null exactly when
    /// <see cref="Search"/> returns null for every term.
    /// </summary>
    public static string? SearchTemplate(RetailerRecord retailer, IReadOnlyList<string> allowedHostSuffixes)
    {
        ArgumentNullException.ThrowIfNull(retailer);
        ArgumentNullException.ThrowIfNull(allowedHostSuffixes);
        return TryValidate(retailer.HomeUrl, retailer.SearchUrlTemplate, allowedHostSuffixes, out _) ? retailer.SearchUrlTemplate : null;
    }

    /// <summary>
    /// The link for <paramref name="value"/> in <paramref name="template"/> under <paramref name="homeUrl"/>, or null when
    /// the value is empty or the URLs fail <see cref="RetailerUrlRules"/>.
    /// </summary>
    public static string? Build(string homeUrl, string? template, string value, IReadOnlyList<string> allowedHostSuffixes)
    {
        ArgumentNullException.ThrowIfNull(allowedHostSuffixes);
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !TryValidate(homeUrl, template, allowedHostSuffixes, out var home))
        {
            return null;
        }

        var link = template!.Replace(RetailerUrlRules.Placeholder, Uri.EscapeDataString(trimmed), StringComparison.Ordinal);
        return Uri.TryCreate(link, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.Equals(uri.Host, home.Host, StringComparison.OrdinalIgnoreCase)
            ? link
            : null;
    }

    /// <summary>The home URL and template pass <see cref="RetailerUrlRules"/> and the home host passes the allowlist.</summary>
    private static bool TryValidate(string? homeUrl, string? template, IReadOnlyList<string> allowedHostSuffixes, out Uri home)
    {
        home = null!;
        if (!RetailerUrlRules.TryParseHome(homeUrl, out var parsed)
            || !RetailerUrlRules.IsHostAllowed(parsed!.Host, allowedHostSuffixes)
            || !RetailerUrlRules.IsValidTemplate(template, parsed))
        {
            return false;
        }

        home = parsed;
        return true;
    }
}

/// <summary>The term to search a retailer for, and whether an Admin reviewed it.</summary>
/// <param name="Term">The text to type into the retailer's search.</param>
/// <param name="Reviewed">True only when it is the product's reviewed shop search term; false for a name fallback.</param>
public sealed record ShopSearchTerm(string Term, bool Reviewed);

/// <summary>
/// Picks the search term of a product in the retailer's search language (plan §6). Pure:
/// <list type="number">
/// <item>the <b>Reviewed</b> <c>ShopSearchTerm</c> of that language (Drafts never reach here: the store returns Reviewed only);</item>
/// <item>the product name in that language;</item>
/// <item>the English name;</item>
/// <item>last resort, the product's display name (its source language).</item>
/// </list>
/// Anything but (1) is flagged <c>Reviewed = false</c>. The language is always the retailer's, never the UI's.
/// </summary>
public static class ShopSearchTerms
{
    public static ShopSearchTerm For(IndexedProduct product, ReviewedShopHints? hints, Language searchLanguage)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!string.IsNullOrWhiteSpace(hints?.ShopSearchTerm))
        {
            return new ShopSearchTerm(hints.ShopSearchTerm.Trim(), true);
        }

        if (product.Names.TryGetValue(searchLanguage, out var inLanguage) && !string.IsNullOrWhiteSpace(inLanguage.Name))
        {
            return new ShopSearchTerm(inLanguage.Name.Trim(), false);
        }

        if (product.Names.TryGetValue(Language.En, out var english) && !string.IsNullOrWhiteSpace(english.Name))
        {
            return new ShopSearchTerm(english.Name.Trim(), false);
        }

        return new ShopSearchTerm(product.NameIn(searchLanguage).Trim(), false);
    }
}

/// <summary>A pack estimate: buy <see cref="Packs"/> × <see cref="Pack"/>, which is <see cref="Buys"/> in total.</summary>
/// <param name="Pack">The reviewed typical pack (a single amount).</param>
/// <param name="Packs">How many packs cover the need (at least 1).</param>
/// <param name="Buys">Packs × pack (1000 g or more reads in kg, 1000 ml or more in l).</param>
public sealed record PackEstimate(Quantity Pack, int Packs, Quantity Buys);

/// <summary>
/// Turns an amount to buy into packs (plan §6). Pure. Works only when <see cref="ShoppingQuantities.AreComparable"/>
/// (grams with kilograms, millilitres with litres, otherwise the very same unit; pieces and grams are <b>never</b>
/// converted): <c>packs = ceil(max(toBuy) / pack)</c>, <c>buys = packs × pack</c>. Otherwise null ("check pack size").
/// </summary>
public static class PackEstimator
{
    /// <summary>More packs than this is not a sensible estimate (null).</summary>
    public const int MaxPacks = 999;

    public static PackEstimate? Estimate(Quantity? toBuy, Quantity? pack)
    {
        if (toBuy is null || pack is null || pack.AmountMax is not null || !ShoppingQuantities.AreComparable(toBuy, pack))
        {
            return null;
        }

        var packBase = pack.Amount!.Value * FactorOf(pack.Unit);
        var needBase = (toBuy.AmountMax ?? toBuy.Amount!.Value) * FactorOf(toBuy.Unit);
        if (packBase <= 0m || needBase <= 0m)
        {
            return null;
        }

        var packs = Math.Ceiling(needBase / packBase);
        if (packs > MaxPacks)
        {
            return null;
        }

        var count = (int)packs;
        var buys = ShoppingQuantities.Combine([new Quantity(count * pack.Amount.Value, null, pack.Unit)])[0];
        return new PackEstimate(pack, count, buys);
    }

    private static decimal FactorOf(Unit unit) => unit is Unit.Kilogram or Unit.Litre ? 1000m : 1m;
}
