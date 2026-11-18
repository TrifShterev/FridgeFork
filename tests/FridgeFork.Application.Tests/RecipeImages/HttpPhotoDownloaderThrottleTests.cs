using System.Net;
using System.Net.Http.Headers;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>
/// The downloader's 429 handling over a stub handler and a manual clock: no network. A 429 throws
/// <see cref="PhotoSourceThrottledException"/> with the Retry-After (seconds or a date), 60 s when there is none, capped at
/// one hour; the request goes out once (never retried) on the "photo-download" client.
/// </summary>
public sealed class HttpPhotoDownloaderThrottleTests
{
    private const string AllowedHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private static readonly Uri AllowedImage = new($"https://{AllowedHost}/legacy/masters/pizza.jpg");
    private static readonly DateTimeOffset Start = new(2026, 11, 11, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RecipeImageOptions Options() => new()
    {
        FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [AllowedHost] },
    };

    private static (HttpPhotoDownloader Downloader, RecordingClients Clients, CannedHandler Handler) Build(
        Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new CannedHandler(respond);
        var clients = new RecordingClients(handler);
        var downloader = new HttpPhotoDownloader(clients, Options(), new ManualClock(Start));
        return (downloader, clients, handler);
    }

    private static HttpResponseMessage TooMany(RetryConditionHeaderValue? retryAfter = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is not null)
        {
            response.Headers.RetryAfter = retryAfter;
        }

        return response;
    }

    [Fact]
    public async Task A429_WithARetryAfterInSeconds_ThrowsWithThatWait()
    {
        var (downloader, _, _) = Build(_ => TooMany(new RetryConditionHeaderValue(TimeSpan.FromSeconds(90))));

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task A429_WithARetryAfterDate_WaitsUntilThatDate()
    {
        var (downloader, _, _) = Build(_ => TooMany(new RetryConditionHeaderValue(Start.AddSeconds(120))));

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public async Task A429_WithNoRetryAfter_WaitsTheSixtySecondDefault()
    {
        var (downloader, _, _) = Build(_ => TooMany());

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(60));
        ex.RetryAfter.ShouldBe(PhotoSourceThrottledException.DefaultRetryAfter);
    }

    [Fact]
    public async Task A429_WithARetryAfterOverAnHour_IsCappedAtAnHour()
    {
        var (downloader, _, _) = Build(_ => TooMany(new RetryConditionHeaderValue(TimeSpan.FromSeconds(7200))));

        var ex = await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        ex.RetryAfter.ShouldBe(TimeSpan.FromHours(1));
        ex.RetryAfter.ShouldBe(HttpPhotoDownloader.MaxRetryAfter);
    }

    [Fact]
    public async Task A429_IsNotRetried_SoTheCallerSeesItAtOnce()
    {
        var (downloader, _, handler) = Build(_ => TooMany(new RetryConditionHeaderValue(TimeSpan.FromSeconds(30))));

        await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task EveryDownload_UsesTheNamedPhotoDownloadClient()
    {
        var (downloader, clients, _) = Build(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/webp") } },
        });

        await using var stream = await downloader.DownloadAsync(AllowedImage, 1_000_000, Token);

        clients.Names.ShouldBe([HttpPhotoDownloader.HttpClientName]);
        HttpPhotoDownloader.HttpClientName.ShouldBe("photo-download");
    }

    [Fact]
    public async Task ThrottledDownload_AlsoUsesTheNamedPhotoDownloadClient()
    {
        var (downloader, clients, _) = Build(_ => TooMany());

        await Should.ThrowAsync<PhotoSourceThrottledException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, Token));

        clients.Names.ShouldBe(["photo-download"]);
    }

    /// <summary>Hands out one client over the canned handler and records the name each one was asked for.</summary>
    private sealed class RecordingClients(HttpMessageHandler handler) : IHttpClientFactory
    {
        private readonly List<string> _names = [];

        public IReadOnlyList<string> Names => _names;

        public HttpClient CreateClient(string name)
        {
            _names.Add(name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }
}
