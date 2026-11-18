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
/// <see cref="IPhotoSearchSource"/> over the Pixabay API (free for commercial use, no attribution required; we credit the
/// photographer anyway). Singleton; registered only when <c>RecipeImages:Search:Pixabay:ApiKey</c> is set.
/// <list type="bullet">
/// <item>Request: <c>GET https://pixabay.com/api/?key=…&amp;q=…&amp;image_type=photo&amp;category=food&amp;safesearch=true&amp;per_page=20&amp;lang=en</c>
/// over the "pixabay" HTTP client (same resilience as "foodiesfeed", except a 429 is not retried, and with the client's
/// request logging removed, so the key in the query string is never logged). Neither the key nor the full URL appears in a
/// log or an exception message.</item>
/// <item>Mapping: <c>Slug = "pixabay-{id}"</c>, <c>Title</c> = the tags as words (≤ 200 characters), <c>PageUrl</c> =
/// <c>pageURL</c>, <c>ImageUrl</c> = <c>largeImageURL</c>, <c>Attribution</c> = "{user} / Pixabay" (≤ 50). A hit whose page
/// or image URL is not plain https on an allowed host is dropped.</item>
/// <item>Pixabay requires requests to be cached for 24 hours: answers are kept in memory per query (case-insensitive) for
/// 24 h; at most <see cref="MaxCachedQueries"/> queries (expired ones go first, then the oldest).</item>
/// <item>Throttling (<see cref="PhotoSourceThrottledException"/>): the daily download cap is reached
/// (<see cref="PhotoSourceBudget"/>; checked before the cache, because a photo that cannot be downloaded is no use), the
/// local sliding-window limiter (default 90 requests per 60 s) has no permit, or Pixabay answered 429 (Retry-After, then
/// X-RateLimit-Reset, then 60 s).</item>
/// </list>
/// </summary>
public sealed partial class PixabayPhotoSource : IPhotoSearchSource, IDisposable
{
    /// <summary>The name of the HTTP client (see <c>AddRecipeImages</c>).</summary>
    public const string HttpClientName = "pixabay";

    /// <summary>The most queries kept in the 24-hour cache.</summary>
    public const int MaxCachedQueries = 5000;

    /// <summary>How long an answer is reused (Pixabay's caching rule).</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    private const string Endpoint = "https://pixabay.com/api/";
    private const int PerPage = 20;
    private const int MaxTitleLength = 200;
    private const long MaxResponseBytes = 1024 * 1024;
    private const string AttributionSuffix = " / Pixabay";
    private const string AttributionAlone = "Pixabay";
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _clients;
    private readonly PixabayOptions _options;
    private readonly PhotoSourceBudget _budget;
    private readonly TimeProvider _clock;
    private readonly ILogger<PixabayPhotoSource> _logger;
    private readonly SlidingWindowRateLimiter _limiter;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public PixabayPhotoSource(
        IHttpClientFactory clients,
        RecipeImageOptions options,
        PhotoSourceBudget budget,
        TimeProvider clock,
        ILogger<PixabayPhotoSource> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _clients = clients;
        _options = options.Search.Pixabay;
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

    public string Name => PhotoSearchSourceNames.Pixabay;

    public async Task<IReadOnlyList<StockPhoto>> SearchAsync(string query, int max, CancellationToken ct)
    {
        var q = PhotoSearchQuery.Normalise(query);
        if (max <= 0 || q.Length == 0)
        {
            return [];
        }

        if (!_budget.HasDownloadsLeft(Name))
        {
            throw new PhotoSourceThrottledException("The Pixabay daily download cap is reached.", _budget.UntilReset());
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
                throw new PhotoSourceThrottledException("The local Pixabay request budget is used up.", wait);
            }
        }

        var photos = await FetchAsync(q, ct);
        Store(q, photos, _clock.GetUtcNow());
        LogSearched(_logger, q, photos.Count);
        return Take(photos, max);
    }

    public void Dispose() => _limiter.Dispose();

    private async Task<IReadOnlyList<StockPhoto>> FetchAsync(string q, CancellationToken ct)
    {
        // Built here so that the key never leaves this method (no log, no exception message carries the URL).
        var url = new Uri(string.Create(
            CultureInfo.InvariantCulture,
            $"{Endpoint}?key={Uri.EscapeDataString(_options.ApiKey ?? string.Empty)}&q={Uri.EscapeDataString(q)}&image_type=photo&category=food&safesearch=true&per_page={PerPage}&lang=en"));

        using var client = _clients.CreateClient(HttpClientName);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new PhotoSourceThrottledException("Pixabay answered 429 Too Many Requests.", RetryAfterOf(response));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(CultureInfo.InvariantCulture, $"Pixabay answered {(int)response.StatusCode}."),
                inner: null,
                response.StatusCode);
        }

        await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 16 }, ct);
        return Map(document.RootElement, _options.AllowedImageHosts ?? []);
    }

    /// <summary>Maps Pixabay's answer to photos; unusable hits are dropped (pure; public for tests).</summary>
    public static IReadOnlyList<StockPhoto> Map(JsonElement root, IReadOnlyCollection<string> allowedHosts)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("hits", out var hits)
            || hits.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var photos = new List<StockPhoto>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hit in hits.EnumerateArray())
        {
            if (hit.ValueKind != JsonValueKind.Object
                || !hit.TryGetProperty("id", out var idElement)
                || idElement.ValueKind != JsonValueKind.Number
                || !idElement.TryGetInt64(out var id)
                || id <= 0)
            {
                continue;
            }

            var slug = string.Create(CultureInfo.InvariantCulture, $"{PhotoSearchSourceNames.Pixabay}-{id}");
            var pageUrl = AllowedUrl(StringOf(hit, "pageURL"), allowedHosts);
            var imageUrl = AllowedUrl(StringOf(hit, "largeImageURL"), allowedHosts);
            var title = TitleFromTags(StringOf(hit, "tags"));
            if (!StockPhotoSlugs.IsValid(slug)
                || pageUrl is null
                || pageUrl.AbsoluteUri.Length > StockPhotoSlugs.MaxPageUrlLength
                || imageUrl is null
                || title.Length == 0
                || !seen.Add(slug))
            {
                continue;
            }

            photos.Add(new StockPhoto(slug, title, pageUrl, imageUrl, AttributionOf(StringOf(hit, "user"))));
        }

        return photos;
    }

    /// <summary>"pizza, food, italian" becomes "pizza food italian" (single line, whole words, at most 200 characters).</summary>
    public static string TitleFromTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var tag in tags.Split(','))
        {
            foreach (var word in StockPhotoAttribution.Clean(tag, MaxTitleLength).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var needed = builder.Length == 0 ? word.Length : word.Length + 1;
                if (builder.Length + needed > MaxTitleLength)
                {
                    return builder.ToString();
                }

                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(word);
            }
        }

        return builder.ToString();
    }

    /// <summary>"{user} / Pixabay", the user cut so that the whole credit fits in 50; "Pixabay" without a user.</summary>
    public static string AttributionOf(string? user)
    {
        var name = StockPhotoAttribution.Clean(user, StockPhotoAttribution.MaxLength - AttributionSuffix.Length);
        return name.Length == 0 ? AttributionAlone : name + AttributionSuffix;
    }

    private static Uri? AllowedUrl(string? value, IReadOnlyCollection<string> allowedHosts) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && FoodiesFeedUrlRules.IsAllowedImageUrl(uri, allowedHosts) ? uri : null;

    private static string? StringOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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
        else if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            wait = TimeSpan.FromSeconds(seconds);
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

    [LoggerMessage(Level = LogLevel.Debug, Message = "Pixabay search \"{Query}\" returned {Count} usable photos")]
    private static partial void LogSearched(ILogger logger, string query, int count);
}
