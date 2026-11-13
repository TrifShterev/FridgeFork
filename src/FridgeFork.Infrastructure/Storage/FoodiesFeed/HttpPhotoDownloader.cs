using System.Net;
using System.Net.Http.Headers;
using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Infrastructure.Storage.FoodiesFeed;

/// <summary>
/// <see cref="IPhotoDownloader"/> over the "photo-download" HTTP client (the bot's standard resilience pipeline, except that
/// a 429 is neither retried nor counted by the circuit breaker). Only https URLs on an allowed image host are fetched
/// (checked again after any redirect); the response must be <c>image/*</c>; the size limit is enforced from
/// <c>Content-Length</c> and again while copying into memory, so a lying or missing length cannot make it read more;
/// reading the body has its own time limit. The allowed hosts are the union of the FoodiesFeed hosts and those of every
/// search source in use (<see cref="RecipeImageOptions.AllowedDownloadHosts"/>). Files on a Wikimedia image host are fetched
/// with the <c>Search:Wikimedia:UserAgent</c> (Wikimedia's policy covers its image hosts too); others with the FoodiesFeed one.
/// A 429 answer throws <see cref="PhotoSourceThrottledException"/> with the Retry-After (default 60 s, at most 1 h), so the
/// caller can pause that photo's source. Singleton.
/// </summary>
public sealed class HttpPhotoDownloader(IHttpClientFactory clients, RecipeImageOptions options, TimeProvider? clock = null) : IPhotoDownloader
{
    /// <summary>The name of the HTTP client (see <c>AddRecipeImages</c>).</summary>
    public const string HttpClientName = "photo-download";

    /// <summary>The longest Retry-After honoured.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<string> _allowedHosts = options.AllowedDownloadHosts();
    private readonly IReadOnlyList<string> _wikimediaHosts = options.Search is { Enabled: true, Wikimedia: { Enabled: true } wikimedia }
        ? wikimedia.EffectiveAllowedImageHosts()
        : [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imageUrl);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);

        var allowedHosts = _allowedHosts;
        if (!FoodiesFeedUrlRules.IsAllowedImageUrl(imageUrl, allowedHosts))
        {
            throw new PhotoDownloadException("The image address is not https on an allowed host.");
        }

        using var client = clients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, imageUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        if (UserAgentFor(imageUrl) is { } userAgent && !request.Headers.UserAgent.TryParseAdd(userAgent))
        {
            request.Headers.UserAgent.Clear();
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new PhotoSourceThrottledException("The image host answered 429 Too Many Requests.", RetryAfterOf(response));
        }

        response.EnsureSuccessStatusCode();

        if (!FoodiesFeedUrlRules.IsAllowedImageUrl(response.RequestMessage?.RequestUri, allowedHosts))
        {
            throw new PhotoDownloadException("The image request was redirected to a host that is not allowed.");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new PhotoDownloadException("The response is not an image.");
        }

        var declared = response.Content.Headers.ContentLength;
        if (declared > maxBytes)
        {
            throw new PhotoDownloadException("The image is larger than the limit.");
        }

        using var bodyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyTimeout.CancelAfter(TimeSpan.FromTicks(options.FoodiesFeed.RequestTimeout.Ticks * 4));

        var buffer = new MemoryStream(declared is > 0 ? (int)Math.Min(declared.Value, maxBytes) : 0);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(bodyTimeout.Token);
            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(chunk, bodyTimeout.Token)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new PhotoDownloadException("The image is larger than the limit.");
                }

                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The User-Agent for <paramref name="imageUrl"/>: the Wikimedia one on a Wikimedia image host (when Wikimedia is in use),
    /// else null (the client's default, the FoodiesFeed bot's).
    /// </summary>
    public string? UserAgentFor(Uri imageUrl)
    {
        ArgumentNullException.ThrowIfNull(imageUrl);
        return _wikimediaHosts.Count > 0
            && FoodiesFeedUrlRules.IsAllowedImageUrl(imageUrl, _wikimediaHosts)
            && !string.IsNullOrWhiteSpace(options.Search.Wikimedia.UserAgent)
                ? options.Search.Wikimedia.UserAgent.Trim()
                : null;
    }

    /// <summary>The wait a 429 asks for: Retry-After (seconds or a date), else 60 s; at most <see cref="MaxRetryAfter"/>.</summary>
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
}
