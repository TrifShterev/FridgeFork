using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Storage.PhotoSearch;

/// <summary>
/// <see cref="IPhotoSearchSource"/> over the Wikimedia Commons API (no API key). Singleton; registered only when
/// <c>RecipeImages:Search:Wikimedia:Enabled</c> is true.
/// <list type="bullet">
/// <item>Request: <c>GET https://commons.wikimedia.org/w/api.php?action=query&amp;format=json&amp;formatversion=2&amp;generator=search&amp;gsrnamespace=6&amp;gsrsearch={query} filetype:bitmap&amp;gsrlimit=20&amp;prop=imageinfo&amp;iiprop=url|size|mime|extmetadata&amp;iiurlwidth=1280&amp;iiextmetadatafilter=…</c>
/// over the "wikimedia" HTTP client (same resilience as "foodiesfeed", except a 429 is not retried), with the
/// <c>Search:Wikimedia:UserAgent</c>.</item>
/// <item>Licences (<see cref="IsAllowedLicence"/>): only CC0, public domain, CC BY and CC BY-SA (any version) are kept;
/// NC, ND, GFDL, unknown or missing licences are dropped.</item>
/// <item>Mapping: <c>Slug = "wikimedia-{pageid}"</c>; <c>Title</c> = the file name (no "File:" prefix, no extension,
/// underscores as spaces) plus the plain text of ImageDescription (≤ 200); <c>PageUrl</c> = <c>descriptionurl</c> (the file
/// page on commons.wikimedia.org, which shows the full licence); <c>ImageUrl</c> = <c>thumburl</c> (<see cref="ThumbWidth"/> px, a standard
/// Wikimedia thumbnail step, now on thumb.wikimedia.org), or the original <c>url</c> only when the original's long edge is
/// at most <see cref="MaxOriginalLongEdge"/> px (Wikimedia rate-limits bots fetching large originals; otherwise the hit is
/// dropped);
/// <c>Attribution</c> = "{artist} / Wikimedia ({licence})" (≤ 50, the artist shortened first). Artist and ImageDescription
/// are HTML: tags are stripped and entities decoded (<see cref="PlainText"/>), so no markup is ever stored. Dropped: URLs that
/// are not plain https or not on an allowed host, a mime other than JPEG/PNG/WebP, a long edge under
/// <see cref="MinLongEdge"/> px, and repeated page ids.</item>
/// <item>Answers are kept in memory per query (case-insensitive) for 24 h; at most <see cref="MaxCachedQueries"/> queries.</item>
/// <item>Throttling (<see cref="PhotoSourceThrottledException"/>): the daily download cap is reached
/// (<see cref="PhotoSourceBudget"/>), the local sliding-window limiter (default 60 requests per 60 s) has no permit, or
/// Wikimedia answered 429 or a <c>maxlag</c> / <c>ratelimited</c> API error (Retry-After, else 60 s).</item>
/// </list>
/// </summary>
public sealed partial class WikimediaPhotoSource : IPhotoSearchSource, IDisposable
{
    /// <summary>The name of the HTTP client (see <c>AddRecipeImages</c>).</summary>
    public const string HttpClientName = "wikimedia";

    /// <summary>The most queries kept in the 24-hour cache.</summary>
    public const int MaxCachedQueries = 5000;

    /// <summary>The least long edge, in pixels, of a usable photo.</summary>
    public const int MinLongEdge = 600;

    /// <summary>The largest long edge, in pixels, of an original file used when there is no usable thumbnail.</summary>
    public const int MaxOriginalLongEdge = 1600;

    /// <summary>The thumbnail width asked for: a standard Wikimedia step (others are rate-limited harder); re-encoded to 1200 px anyway.</summary>
    public const int ThumbWidth = 1280;

    /// <summary>The only host file page (credit) URLs may be on.</summary>
    public const string PageHost = "commons.wikimedia.org";

    /// <summary>How long an answer is reused.</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    private const string Endpoint = "https://commons.wikimedia.org/w/api.php";
    private const int SearchLimit = 20;
    private const int MaxTitleLength = 200;
    private const int MaxLicenceLength = 30;
    private const int MaxHtmlLength = 20_000;
    private const long MaxResponseBytes = 4 * 1024 * 1024;
    private const string WikimediaCredit = "Wikimedia";
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private static readonly string[] AllowedMimes = ["image/jpeg", "image/png", "image/webp"];
    private static readonly char[] LicenceSeparators = [' ', '-', '_', '/', ',', ';', '(', ')', '+'];

    private readonly IHttpClientFactory _clients;
    private readonly WikimediaOptions _options;
    private readonly IReadOnlyList<string> _allowedHosts;
    private readonly PhotoSourceBudget _budget;
    private readonly TimeProvider _clock;
    private readonly ILogger<WikimediaPhotoSource> _logger;
    private readonly SlidingWindowRateLimiter _limiter;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public WikimediaPhotoSource(
        IHttpClientFactory clients,
        RecipeImageOptions options,
        PhotoSourceBudget budget,
        TimeProvider clock,
        ILogger<WikimediaPhotoSource> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _clients = clients;
        _options = options.Search.Wikimedia;
        _allowedHosts = _options.EffectiveAllowedImageHosts();
        _budget = budget;
        _clock = clock;
        _logger = logger;
        _limiter = new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = _options.RequestsPerWindow,
            Window = _options.Window,
            SegmentsPerWindow = 6,
            QueueLimit = 0,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        });
    }

    public string Name => PhotoSearchSourceNames.Wikimedia;

    public async Task<IReadOnlyList<StockPhoto>> SearchAsync(string query, int max, CancellationToken ct)
    {
        var q = PhotoSearchQuery.Normalise(query);
        if (max <= 0 || q.Length == 0)
        {
            return [];
        }

        if (!_budget.HasDownloadsLeft(Name))
        {
            throw new PhotoSourceThrottledException("The Wikimedia daily download cap is reached.", _budget.UntilReset());
        }

        var now = _clock.GetUtcNow();
        if (_cache.TryGetValue(q, out var cached) && now - cached.At < CacheTtl)
        {
            return Take(cached.Photos, max);
        }

        using (var lease = _limiter.AttemptAcquire(1))
        {
            if (!lease.IsAcquired)
            {
                var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? retryAfter
                    : _options.Window / 6;
                throw new PhotoSourceThrottledException("The local Wikimedia request budget is used up.", wait);
            }
        }

        var photos = await FetchAsync(q, ct);
        Store(q, photos, _clock.GetUtcNow());
        LogSearched(_logger, q, photos.Count);
        return Take(photos, max);
    }

    public void Dispose() => _limiter.Dispose();

    /// <summary>The request URL for the normalised query <paramref name="q"/> (pure; public for tests).</summary>
    public static Uri RequestUri(string q) => new(string.Create(
        CultureInfo.InvariantCulture,
        $"{Endpoint}?action=query&format=json&formatversion=2&generator=search&gsrnamespace=6&gsrsearch={Uri.EscapeDataString(q + " filetype:bitmap")}&gsrlimit={SearchLimit}&prop=imageinfo&iiprop={Uri.EscapeDataString("url|size|mime|extmetadata")}&iiurlwidth={ThumbWidth}&iiextmetadatafilter={Uri.EscapeDataString("LicenseShortName|License|Artist|ImageDescription|UsageTerms|AttributionRequired")}"));

    private async Task<IReadOnlyList<StockPhoto>> FetchAsync(string q, CancellationToken ct)
    {
        using var client = _clients.CreateClient(HttpClientName);
        using var response = await client.GetAsync(RequestUri(q), HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new PhotoSourceThrottledException("Wikimedia answered 429 Too Many Requests.", RetryAfterOf(response));
        }

        if (response.Headers.TryGetValues("MediaWiki-API-Error", out var apiErrors)
            && apiErrors.Any(IsThrottleCode))
        {
            throw new PhotoSourceThrottledException("Wikimedia asked the bot to slow down.", RetryAfterOf(response));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(CultureInfo.InvariantCulture, $"Wikimedia answered {(int)response.StatusCode}."),
                inner: null,
                response.StatusCode);
        }

        await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 16 }, ct);
        var root = document.RootElement;
        var error = ApiErrorCode(root);
        if (error is not null)
        {
            if (IsThrottleCode(error))
            {
                throw new PhotoSourceThrottledException("Wikimedia asked the bot to slow down.", RetryAfterOf(response));
            }

            throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"Wikimedia answered the API error \"{SafeCode(error)}\"."));
        }

        return Map(root, _allowedHosts);
    }

    /// <summary>The <c>error.code</c> of an API answer, or null when it is not an error (pure; public for tests).</summary>
    public static string? ApiErrorCode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error))
        {
            return null;
        }

        return error.ValueKind == JsonValueKind.Object && StringOf(error, "code") is { Length: > 0 } code ? code : "unknown";
    }

    /// <summary>True for the API error codes that mean "slow down": <c>maxlag</c> and <c>ratelimited</c>.</summary>
    public static bool IsThrottleCode(string? code) =>
        string.Equals(code?.Trim(), "maxlag", StringComparison.OrdinalIgnoreCase)
        || string.Equals(code?.Trim(), "ratelimited", StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps the API's answer to photos, in search rank order; unusable hits are dropped (pure; public for tests).</summary>
    public static IReadOnlyList<StockPhoto> Map(JsonElement root, IReadOnlyCollection<string> allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("query", out var query)
            || query.ValueKind != JsonValueKind.Object
            || !query.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ranked = new List<(int Rank, StockPhoto Photo)>();
        var seen = new HashSet<long>();
        foreach (var page in pages.EnumerateArray())
        {
            if (MapPage(page, allowedHosts) is not { } hit || !seen.Add(hit.PageId))
            {
                continue;
            }

            ranked.Add((hit.Rank, hit.Photo));
        }

        return [.. ranked.OrderBy(r => r.Rank).Select(r => r.Photo)];
    }

    private static (long PageId, int Rank, StockPhoto Photo)? MapPage(JsonElement page, IReadOnlyCollection<string> allowedHosts)
    {
        if (page.ValueKind != JsonValueKind.Object
            || !page.TryGetProperty("pageid", out var idElement)
            || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out var pageId)
            || pageId <= 0
            || !page.TryGetProperty("imageinfo", out var infos)
            || infos.ValueKind != JsonValueKind.Array
            || infos.GetArrayLength() == 0)
        {
            return null;
        }

        var info = infos[0];
        if (info.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var mime = StringOf(info, "mime");
        if (mime is null || !AllowedMimes.Contains(mime.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var longEdge = Math.Max(IntOf(info, "width"), IntOf(info, "height"));
        if (longEdge < MinLongEdge)
        {
            return null;
        }

        var metadata = info.TryGetProperty("extmetadata", out var extmetadata) && extmetadata.ValueKind == JsonValueKind.Object
            ? extmetadata
            : default;
        var license = MetadataOf(metadata, "License");
        var licenseShortName = MetadataOf(metadata, "LicenseShortName");
        if (!IsAllowedLicence(license, licenseShortName))
        {
            return null;
        }

        var pageUrl = HttpsUrl(StringOf(info, "descriptionurl"), [PageHost]);
        // The thumbnail; the original only when it is small (Wikimedia rate-limits bots that fetch large originals).
        var imageUrl = HttpsUrl(StringOf(info, "thumburl"), allowedHosts)
            ?? (longEdge <= MaxOriginalLongEdge ? HttpsUrl(StringOf(info, "url"), allowedHosts) : null);
        var slug = string.Create(CultureInfo.InvariantCulture, $"{PhotoSearchSourceNames.Wikimedia}-{pageId}");
        var title = TitleOf(StringOf(page, "title"), MetadataOf(metadata, "ImageDescription"));
        if (!StockPhotoSlugs.IsValid(slug)
            || pageUrl is null
            || pageUrl.AbsoluteUri.Length > StockPhotoSlugs.MaxPageUrlLength
            || imageUrl is null
            || title.Length == 0)
        {
            return null;
        }

        var rank = page.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i)
            ? i
            : int.MaxValue;
        var attribution = AttributionOf(MetadataOf(metadata, "Artist"), string.IsNullOrWhiteSpace(licenseShortName) ? license : licenseShortName);
        return (pageId, rank, new StockPhoto(slug, title, pageUrl, imageUrl, attribution));
    }

    /// <summary>
    /// True when the file's licence allows commercial use without extra licence text: CC0, public domain ("pd", "PD-…",
    /// "Public domain"), CC BY or CC BY-SA of any version (and port). False for NC, ND, GFDL, any other or no licence. Every
    /// value given (the <c>License</c> code and the <c>LicenseShortName</c>) must pass; at least one must be given (pure).
    /// </summary>
    public static bool IsAllowedLicence(string? license, string? licenseShortName)
    {
        var values = new[] { license, licenseShortName }
            .Select(PlainText)
            .Where(v => v.Length > 0)
            .ToList();
        return values.Count > 0 && values.TrueForAll(IsAllowedLicenceValue);
    }

    private static bool IsAllowedLicenceValue(string value)
    {
        var lower = value.ToLowerInvariant();
        if (lower.Contains("noncommercial", StringComparison.Ordinal)
            || lower.Contains("non-commercial", StringComparison.Ordinal)
            || lower.Contains("non commercial", StringComparison.Ordinal)
            || lower.Contains("noderiv", StringComparison.Ordinal)
            || lower.Contains("no derivative", StringComparison.Ordinal))
        {
            return false;
        }

        var tokens = lower.Split(LicenceSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || tokens.Any(t => t is "nc" or "nd" or "gfdl" or "fdl"))
        {
            return false;
        }

        // Public domain: "pd", "PD-old", "PD-self", "Public domain", "Public Domain Mark 1.0".
        if (tokens[0] == "pd" || (tokens.Length >= 2 && tokens[0] == "public" && tokens[1] == "domain"))
        {
            return true;
        }

        // CC0, optionally with a version ("CC0 1.0").
        if (tokens[0] == "cc0")
        {
            return tokens.Skip(1).All(IsVersion);
        }

        // CC BY / CC BY-SA, any version and port ("cc-by-sa-3.0-de", "CC BY 2.0", "cc-by-sa-3.0,2.5,2.0,1.0").
        if (tokens.Length >= 2 && tokens[0] == "cc" && tokens[1] == "by")
        {
            var rest = tokens.Skip(2).ToList();
            if (rest.Count > 0 && rest[0] == "sa")
            {
                rest.RemoveAt(0);
            }

            return rest.TrueForAll(t => IsVersion(t) || IsPortOrQualifier(t));
        }

        return false;
    }

    private static bool IsVersion(string token) =>
        token.Length is > 0 and <= 8 && token.Any(char.IsAsciiDigit) && token.All(c => char.IsAsciiDigit(c) || c == '.');

    /// <summary>A jurisdiction port ("de", "igo") or "migrated"; never "sa" or "by" again ("nc" and "nd" are already rejected).</summary>
    private static bool IsPortOrQualifier(string token) =>
        token == "migrated" || (token.Length is 2 or 3 && token.All(char.IsAsciiLetterLower) && token is not ("sa" or "by"));

    /// <summary>
    /// "File:Spaghetti_alla_carbonara.jpg" plus the plain text of the description: "Spaghetti alla carbonara Pasta with egg
    /// and guanciale" (single line, whole words, at most 200 characters; empty when nothing is left).
    /// </summary>
    public static string TitleOf(string? fileTitle, string? descriptionHtml)
    {
        var name = (fileTitle ?? string.Empty).Trim();
        if (name.StartsWith("File:", StringComparison.OrdinalIgnoreCase))
        {
            name = name["File:".Length..];
        }

        var dot = name.LastIndexOf('.');
        if (dot > 0 && name.Length - dot <= 6)
        {
            name = name[..dot];
        }

        name = name.Replace('_', ' ');
        return WholeWords(PlainText(name) + " " + PlainText(descriptionHtml), MaxTitleLength);
    }

    /// <summary>
    /// "{artist} / Wikimedia ({licence})", at most 50 characters: the artist is shortened first so that the Wikimedia and
    /// licence part survives; "Wikimedia ({licence})" without an artist. Both inputs may be HTML.
    /// </summary>
    public static string AttributionOf(string? artistHtml, string? licenceShortName)
    {
        var licence = StockPhotoAttribution.Clean(PlainText(licenceShortName), MaxLicenceLength);
        var credit = licence.Length == 0 ? WikimediaCredit : $"{WikimediaCredit} ({licence})";
        var suffix = " / " + credit;
        var artist = StockPhotoAttribution.Clean(PlainText(artistHtml), StockPhotoAttribution.MaxLength - suffix.Length);
        return StockPhotoAttribution.Clean(artist.Length == 0 ? credit : artist + suffix);
    }

    /// <summary>
    /// The plain text of an HTML fragment: tags (and the content of script and style elements) removed, entities decoded,
    /// any angle bracket left after decoding dropped, white space collapsed to single spaces. Never returns markup (pure).
    /// </summary>
    public static string PlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = html.Length > MaxHtmlLength ? html[..MaxHtmlLength] : html;
        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c != '<')
            {
                builder.Append(c);
                i++;
                continue;
            }

            var end = text.IndexOf('>', i + 1);
            if (end < 0)
            {
                // An unclosed tag: the rest is markup.
                break;
            }

            var skipTo = end + 1;
            var element = OpeningElementName(text, i + 1, end);
            if (element is "script" or "style")
            {
                var close = text.IndexOf("</" + element, skipTo, StringComparison.OrdinalIgnoreCase);
                var closeEnd = close < 0 ? -1 : text.IndexOf('>', close);
                skipTo = closeEnd < 0 ? text.Length : closeEnd + 1;
            }

            builder.Append(' ');
            i = skipTo;
        }

        var decoded = WebUtility.HtmlDecode(builder.ToString()).Replace('<', ' ').Replace('>', ' ');
        return StockPhotoAttribution.Clean(decoded, Math.Max(1, decoded.Length));
    }

    /// <summary>The lower-case name of an opening tag between <paramref name="start"/> and <paramref name="end"/>; null for a closing tag or comment.</summary>
    private static string? OpeningElementName(string text, int start, int end)
    {
        var n = start;
        while (n < end && char.IsAsciiLetter(text[n]))
        {
            n++;
        }

        return n == start ? null : text[start..n].ToLowerInvariant();
    }

    private static string WholeWords(string text, int maxLength)
    {
        var builder = new StringBuilder();
        foreach (var word in StockPhotoAttribution.Clean(text, Math.Max(1, text.Length)).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var needed = builder.Length == 0 ? word.Length : word.Length + 1;
            if (builder.Length + needed > maxLength)
            {
                break;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(word);
        }

        return builder.ToString();
    }

    private static Uri? HttpsUrl(string? value, IReadOnlyCollection<string> allowedHosts) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && FoodiesFeedUrlRules.IsAllowedImageUrl(uri, allowedHosts) ? uri : null;

    private static string? StringOf(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long IntOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : 0;

    /// <summary>The string <c>value</c> of an extmetadata field, or null.</summary>
    private static string? MetadataOf(JsonElement metadata, string field) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(field, out var entry) ? StringOf(entry, "value") : null;

    /// <summary>An API error code safe to put in a message (letters, digits, '-' and '_', at most 40).</summary>
    private static string SafeCode(string code)
    {
        var safe = string.Concat(code.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(40));
        return safe.Length == 0 ? "unknown" : safe;
    }

    private static IReadOnlyList<StockPhoto> Take(IReadOnlyList<StockPhoto> photos, int max) =>
        photos.Count <= max ? photos : [.. photos.Take(max)];

    private TimeSpan RetryAfterOf(HttpResponseMessage response)
    {
        TimeSpan? wait = null;
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            wait = delta;
        }
        else if (retryAfter?.Date is { } date)
        {
            wait = date - _clock.GetUtcNow();
        }

        if (wait is not { } value || value <= TimeSpan.Zero)
        {
            return PhotoSourceThrottledException.DefaultRetryAfter;
        }

        return value > MaxRetryAfter ? MaxRetryAfter : value;
    }

    private void Store(string q, IReadOnlyList<StockPhoto> photos, DateTimeOffset now)
    {
        if (_cache.Count >= MaxCachedQueries)
        {
            foreach (var expired in _cache.Where(e => now - e.Value.At >= CacheTtl).Select(e => e.Key).ToList())
            {
                _cache.TryRemove(expired, out _);
            }

            if (_cache.Count >= MaxCachedQueries)
            {
                foreach (var oldest in _cache.OrderBy(e => e.Value.At).Take((MaxCachedQueries / 10) + 1).Select(e => e.Key).ToList())
                {
                    _cache.TryRemove(oldest, out _);
                }
            }
        }

        _cache[q] = new CacheEntry(now, photos);
    }

    private sealed record CacheEntry(DateTimeOffset At, IReadOnlyList<StockPhoto> Photos);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Wikimedia search \"{Query}\" returned {Count} usable photos")]
    private static partial void LogSearched(ILogger logger, string query, int count);
}
