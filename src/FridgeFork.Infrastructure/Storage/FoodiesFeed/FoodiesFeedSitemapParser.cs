using System.Text.RegularExpressions;
using System.Xml.Linq;
using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Infrastructure.Storage.FoodiesFeed;

/// <summary>
/// Reads the FoodiesFeed sitemaps (pure functions over an already loaded document, so they can be tested with a fixture).
/// The sitemap index lists <c>photos-N.xml</c> files; each is a <c>urlset</c> whose <c>url</c> entries hold a photo page
/// (<c>loc</c>) and its image file (<c>image:image/image:loc</c>). There is no title: it comes from the slug. Nothing in the
/// documents is trusted: entries that are not https, are on another host, or are outside the photo path are skipped.
/// </summary>
public static partial class FoodiesFeedSitemapParser
{
    private static readonly XNamespace Sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly XNamespace Image = "http://www.google.com/schemas/sitemap-image/1.1";

    /// <summary>
    /// The photo sitemaps listed by a sitemap index: https URLs on the index's own host whose file name is
    /// <c>photos-{number}.xml</c> (so <c>pages.xml</c> and anything else is skipped). Empty when the document is not a sitemap index.
    /// </summary>
    public static IReadOnlyList<Uri> ParseChildSitemaps(XDocument document, Uri indexUrl)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(indexUrl);
        if (document.Root?.Name != Sitemap + "sitemapindex")
        {
            return [];
        }

        var result = new List<Uri>();
        foreach (var location in document.Root.Elements(Sitemap + "sitemap").Select(s => s.Element(Sitemap + "loc")?.Value))
        {
            if (Uri.TryCreate(location?.Trim(), UriKind.Absolute, out var uri)
                && FoodiesFeedUrlRules.IsOnSite(uri, indexUrl.Host)
                && string.IsNullOrEmpty(uri.Query)
                && PhotoSitemapFile().IsMatch(uri.AbsolutePath)
                && !result.Contains(uri))
            {
                result.Add(uri);
            }
        }

        return result;
    }

    /// <summary>
    /// The usable photos of one sitemap: the page URL is https on <paramref name="siteHost"/>, a single segment below
    /// <see cref="FoodiesFeedOptions.PhotoPagePathPrefix"/> and a valid slug; the image URL is https on one of
    /// <see cref="FoodiesFeedOptions.AllowedImageHosts"/>. The first allowed image of an entry is used. Empty when the document
    /// is not a <c>urlset</c>.
    /// </summary>
    public static IEnumerable<StockPhoto> ParsePhotos(XDocument document, FoodiesFeedOptions options, string siteHost)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(siteHost);
        if (document.Root?.Name != Sitemap + "urlset")
        {
            yield break;
        }

        var prefix = options.PhotoPagePathPrefix;
        foreach (var entry in document.Root.Elements(Sitemap + "url"))
        {
            if (!TryReadPage(entry.Element(Sitemap + "loc")?.Value, siteHost, prefix, out var slug, out var pageUrl))
            {
                continue;
            }

            var imageUrl = entry.Elements(Image + "image")
                .Select(image => Uri.TryCreate(image.Element(Image + "loc")?.Value?.Trim(), UriKind.Absolute, out var uri) ? uri : null)
                .FirstOrDefault(uri => FoodiesFeedUrlRules.IsAllowedImageUrl(uri, options.AllowedImageHosts));
            if (imageUrl is null)
            {
                continue;
            }

            yield return new StockPhoto(slug, StockPhotoSlugs.ToTitle(slug), pageUrl, imageUrl);
        }
    }

    private static bool TryReadPage(string? location, string siteHost, string prefix, out string slug, out Uri pageUrl)
    {
        slug = string.Empty;
        pageUrl = null!;
        if (!Uri.TryCreate(location?.Trim(), UriKind.Absolute, out var uri)
            || !FoodiesFeedUrlRules.IsOnSite(uri, siteHost)
            || !uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = uri.AbsolutePath[prefix.Length..].TrimEnd('/');
        if (!StockPhotoSlugs.IsValid(candidate))
        {
            return false;
        }

        // Rebuilt from its parts: no query or fragment survives.
        var page = new Uri($"https://{uri.Host}{prefix}{candidate}", UriKind.Absolute);
        if (page.AbsoluteUri.Length > StockPhotoSlugs.MaxPageUrlLength)
        {
            return false;
        }

        slug = candidate;
        pageUrl = page;
        return true;
    }

    [GeneratedRegex(@"(?:^|/)photos-\d+\.xml\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 100)]
    private static partial Regex PhotoSitemapFile();
}
