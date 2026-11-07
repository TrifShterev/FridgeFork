using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using FridgeFork.Application.RecipeImages;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Storage.FoodiesFeed;

/// <summary>
/// <see cref="IPhotoCatalogSource"/> over the FoodiesFeed image sitemap (the site has no RSS feed): the sitemap index, then
/// every <c>photos-N.xml</c> it lists, each streamed through <c>XDocument.LoadAsync</c> (about 1.5 MB per file; no DTD, no
/// external entities, a character limit). A child file that fails is skipped and logged; the index failing, or no photo at all,
/// is a failure the caller retries. Singleton: it takes a client from the factory per call.
/// </summary>
public sealed partial class FoodiesFeedSitemapSource(
    IHttpClientFactory clients,
    RecipeImageOptions options,
    ILogger<FoodiesFeedSitemapSource> logger) : IPhotoCatalogSource
{
    /// <summary>The name of the HTTP client (see <c>AddRecipeImages</c>).</summary>
    public const string HttpClientName = "foodiesfeed";

    private const long MaxSitemapCharacters = 50_000_000;

    public async IAsyncEnumerable<StockPhoto> StreamPhotosAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var source = options.FoodiesFeed;
        var indexUrl = new Uri(source.SitemapIndexUrl, UriKind.Absolute);
        if (!FoodiesFeedUrlRules.IsPlainHttps(indexUrl))
        {
            throw new InvalidOperationException("RecipeImages:FoodiesFeed:SitemapIndexUrl must be an https URL.");
        }

        using var client = clients.CreateClient(HttpClientName);
        var index = await LoadAsync(client, indexUrl, cancellationToken);
        var children = FoodiesFeedSitemapParser.ParseChildSitemaps(index, indexUrl);
        LogChildren(logger, children.Count);

        foreach (var child in children)
        {
            XDocument? document = null;
            try
            {
                document = await LoadAsync(client, child, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or XmlException or InvalidDataException or TaskCanceledException
                && !cancellationToken.IsCancellationRequested)
            {
                LogChildFailed(logger, ex, child);
            }

            if (document is null)
            {
                continue;
            }

            foreach (var photo in FoodiesFeedSitemapParser.ParsePhotos(document, source, indexUrl.Host))
            {
                yield return photo;
            }
        }
    }

    private static async Task<XDocument> LoadAsync(HttpClient client, Uri url, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        // A redirect must stay on the same host over https.
        var finalUrl = response.RequestMessage?.RequestUri;
        if (!FoodiesFeedUrlRules.IsOnSite(finalUrl, url.Host))
        {
            throw new InvalidDataException("The sitemap request was redirected away from the site.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSitemapCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        using var reader = XmlReader.Create(stream, settings);
        return await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "FoodiesFeed sitemap index lists {ChildCount} photo sitemaps")]
    private static partial void LogChildren(ILogger logger, int childCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FoodiesFeed sitemap {Url} could not be read; skipped")]
    private static partial void LogChildFailed(ILogger logger, Exception exception, Uri url);
}
