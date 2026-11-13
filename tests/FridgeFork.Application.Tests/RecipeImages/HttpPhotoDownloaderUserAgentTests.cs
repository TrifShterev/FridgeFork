using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Tests.RecipeImages.PhotoSearch;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>
/// Which User-Agent the downloader puts on each request, over a capturing stub handler: no network. Files on a Wikimedia
/// image host (upload or thumb) carry the Wikimedia User-Agent when Wikimedia is in use; FoodiesFeed and Pixabay requests
/// carry no per-request User-Agent (the client default applies).
/// </summary>
public sealed class HttpPhotoDownloaderUserAgentTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string PixabayHost = "cdn.pixabay.com";
    private const string WikimediaAgent = "FridgeForkTest/9.9 (test)";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RecipeImageOptions Options(bool wikimediaOn = true, string? wikimediaAgent = WikimediaAgent)
    {
        var options = new RecipeImageOptions
        {
            FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [FoodiesHost] },
            Search = new PhotoSearchOptions
            {
                Enabled = true,
                Pixabay = new PixabayOptions { ApiKey = "test-key", AllowedImageHosts = [PixabayHost] },
                Wikimedia = new WikimediaOptions { Enabled = wikimediaOn, UserAgent = wikimediaAgent ?? "FridgeForkImageBot/1.0" },
            },
        };
        return options;
    }

    /// <summary>The User-Agent headers the request carried (per request, not the client default), in order.</summary>
    private static async Task<IReadOnlyList<string>> AgentsSentFor(RecipeImageOptions options, string url)
    {
        var handler = new CapturingHandler();
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await using var stream = await downloader.DownloadAsync(new Uri(url), 1_000_000, Token);

        return handler.Agents;
    }

    [Theory]
    [InlineData("https://upload.wikimedia.org/wikipedia/commons/a/ab/Carbonara_full.jpg")]
    [InlineData("https://thumb.wikimedia.org/wikipedia/commons/thumb/e/e8/Miso_Soup_001.jpg/1280px-Miso_Soup_001.jpg?utm_source=commons.wikimedia.org")]
    public async Task AWikimediaImageHost_GetsTheWikimediaUserAgent_WhenWikimediaIsOn(string url)
    {
        var agents = await AgentsSentFor(Options(), url);

        agents.ShouldHaveSingleItem().ShouldContain("FridgeForkTest/9.9");
    }

    [Fact]
    public async Task AWikimediaImageHost_GetsTheDefaultBotAgent_WhenNoWikimediaAgentIsConfigured()
    {
        var agents = await AgentsSentFor(Options(wikimediaAgent: null), "https://thumb.wikimedia.org/a/b.jpg");

        agents.ShouldHaveSingleItem().ShouldContain("FridgeForkImageBot/1.0");
    }

    [Fact]
    public async Task AFoodiesFeedImageHost_CarriesNoPerRequestUserAgent()
    {
        var agents = await AgentsSentFor(Options(), $"https://{FoodiesHost}/legacy/masters/pizza.jpg");

        agents.ShouldHaveSingleItem().ShouldBe(string.Empty);
    }

    [Fact]
    public async Task APixabayImageHost_CarriesNoPerRequestUserAgent()
    {
        var agents = await AgentsSentFor(Options(), $"https://{PixabayHost}/photo/2020/pizza.jpg");

        agents.ShouldHaveSingleItem().ShouldBe(string.Empty);
    }

    [Fact]
    public async Task AWikimediaUserAgent_IsNotSentToFoodiesFeedOrPixabay_EvenWithWikimediaOn()
    {
        var options = Options();

        var foodies = await AgentsSentFor(options, $"https://{FoodiesHost}/legacy/masters/pizza.jpg");
        var pixabay = await AgentsSentFor(options, $"https://{PixabayHost}/photo/2020/pizza.jpg");

        foodies.Concat(pixabay).ShouldAllBe(agent => !agent.Contains("FridgeForkTest", StringComparison.Ordinal));
    }

    [Fact]
    public void UserAgentFor_ReturnsTheWikimediaAgentOnItsImageHosts_AndNullElsewhere()
    {
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(new CapturingHandler()), Options());

        downloader.UserAgentFor(new Uri("https://upload.wikimedia.org/a.jpg")).ShouldBe(WikimediaAgent);
        downloader.UserAgentFor(new Uri("https://thumb.wikimedia.org/a.jpg")).ShouldBe(WikimediaAgent);
        downloader.UserAgentFor(new Uri($"https://{FoodiesHost}/a.jpg")).ShouldBeNull();
        downloader.UserAgentFor(new Uri($"https://{PixabayHost}/a.jpg")).ShouldBeNull();
    }

    [Fact]
    public void UserAgentFor_IsNullOnAWikimediaHost_WhenWikimediaIsOff()
    {
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(new CapturingHandler()), Options(wikimediaOn: false));

        downloader.UserAgentFor(new Uri("https://upload.wikimedia.org/a.jpg")).ShouldBeNull();
    }

    /// <summary>Records the per-request User-Agent of each request (empty when the request carries none) and answers an image.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly List<string> _agents = [];

        public IReadOnlyList<string> Agents => _agents;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _agents.Add(string.Join(" ", request.Headers.UserAgent.Select(a => a.ToString())));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/jpeg") } },
                RequestMessage = request,
            };
            return Task.FromResult(response);
        }
    }
}
