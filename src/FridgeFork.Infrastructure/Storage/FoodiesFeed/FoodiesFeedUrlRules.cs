namespace FridgeFork.Infrastructure.Storage.FoodiesFeed;

/// <summary>
/// The address checks that keep the photo bot on the two places it may talk to (the SSRF guard): the photo site (page and
/// sitemap URLs) and the allowed image hosts (image files). Everything must be <c>https</c>, on the default port, without
/// user info.
/// </summary>
public static class FoodiesFeedUrlRules
{
    /// <summary>True for an absolute https URL on port 443 without user info.</summary>
    public static bool IsPlainHttps(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true }
        && string.IsNullOrEmpty(uri.UserInfo)
        && !string.IsNullOrEmpty(uri.Host);

    /// <summary>True when <paramref name="uri"/> is a plain https URL whose host is one of <paramref name="allowedHosts"/> (case-insensitive, exact).</summary>
    public static bool IsAllowedImageUrl(Uri? uri, IEnumerable<string> allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);
        return IsPlainHttps(uri) && allowedHosts.Any(host => string.Equals(host?.Trim(), uri!.Host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when <paramref name="uri"/> is a plain https URL on <paramref name="siteHost"/>.</summary>
    public static bool IsOnSite(Uri? uri, string siteHost) =>
        IsPlainHttps(uri) && string.Equals(uri!.Host, siteHost, StringComparison.OrdinalIgnoreCase);
}
