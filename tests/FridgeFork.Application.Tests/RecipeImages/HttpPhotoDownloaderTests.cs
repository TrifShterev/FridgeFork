using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>
/// The stock-photo downloader over a stub handler: no network. Address checks happen before any request is sent; the
/// content type and the size limit (declared and while reading) are enforced on the response.
/// </summary>
public sealed class HttpPhotoDownloaderTests
{
    private const string AllowedHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private static readonly Uri AllowedImage = new($"https://{AllowedHost}/legacy/masters/pizza.jpg");

    private static RecipeImageOptions Options() => new()
    {
        FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [AllowedHost] },
    };

    private static HttpPhotoDownloader Downloader(StubHandler handler) =>
        new(new StubClientFactory(handler), Options());

    [Theory]
    [InlineData("https://evil.example.com/legacy/masters/pizza.jpg")]
    [InlineData("https://www.foodiesfeed.com/free-food-photo/pizza")]
    [InlineData("http://" + AllowedHost + "/legacy/masters/pizza.jpg")]
    [InlineData("https://" + AllowedHost + ":8443/legacy/masters/pizza.jpg")]
    [InlineData("https://user@" + AllowedHost + "/legacy/masters/pizza.jpg")]
    public async Task AddressesThatAreNotAllowedHttpsImages_AreRefused_BeforeAnyRequest(string url)
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("No request should be sent."));
        var downloader = Downloader(handler);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri(url), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task AHostMatch_IsCaseInsensitive()
    {
        var handler = new StubHandler(_ => Image(new byte[] { 1, 2, 3 }, "image/webp"));
        var downloader = Downloader(handler);

        await using var stream = await downloader.DownloadAsync(
            new Uri($"https://{AllowedHost.ToUpperInvariant()}/legacy/masters/pizza.jpg"), 1_000_000, TestContext.Current.CancellationToken);

        stream.Length.ShouldBe(3);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("application/octet-stream")]
    [InlineData("application/json")]
    public async Task ANonImageContentType_IsRefused(string contentType)
    {
        var handler = new StubHandler(_ => Image(new byte[] { 1, 2, 3 }, contentType));
        var downloader = Downloader(handler);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADeclaredLengthOverTheLimit_IsRefused_BeforeReadingTheBody()
    {
        // ByteArrayContent declares its real length (100), which is over the 50-byte limit.
        var handler = new StubHandler(_ => Image(new byte[100], "image/jpeg"));
        var downloader = Downloader(handler);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(AllowedImage, 50, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ABodyOverTheLimitWithoutADeclaredLength_IsRefusedWhileReading()
    {
        // A stream body has no Content-Length, so only the read loop can catch the excess.
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[100])) { Headers = { ContentType = new("image/png") } },
        });
        var downloader = Downloader(handler);

        var ex = await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(AllowedImage, 50, TestContext.Current.CancellationToken));
        ex.Message.ShouldContain("larger");
    }

    [Fact]
    public async Task AnImageWithinTheLimit_ReturnsAReadableStream_WithTheExactBytes()
    {
        var bytes = Enumerable.Range(0, 2048).Select(i => (byte)(i % 251)).ToArray();
        var handler = new StubHandler(_ => Image(bytes, "image/webp"));
        var downloader = Downloader(handler);

        await using var stream = await downloader.DownloadAsync(AllowedImage, 4096, TestContext.Current.CancellationToken);

        stream.CanRead.ShouldBeTrue();
        stream.Position.ShouldBe(0);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        copy.ToArray().ShouldBe(bytes);
        handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task ANonSuccessStatus_IsAnError_NotAPhoto()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var downloader = Downloader(handler);

        await Should.ThrowAsync<HttpRequestException>(() =>
            downloader.DownloadAsync(AllowedImage, 1_000_000, TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Image(byte[] bytes, string contentType) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new(contentType) } },
    };

    /// <summary>Counts the requests and answers each one from a delegate.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var response = respond(request);

            // The real transport always reports the request a response answers (the downloader checks its final address).
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    private sealed class StubClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
