using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using FridgeFork.Infrastructure.Storage.PhotoSearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The DI seam of the Wikimedia source (registered only when switched on, over the "wikimedia" client with the configured
/// User-Agent) and the downloader's allow list for Commons image hosts. No network: the downloader runs over a canned handler.
/// </summary>
public sealed class WikimediaRegistrationTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string CommonsImages = "upload.wikimedia.org";

    /// <summary>The configuration of the worker's search section; Wikimedia on/off/absent, its User-Agent and a Pixabay key.</summary>
    private static IConfiguration Config(bool? wikimediaEnabled, string? userAgent = null, string? pixabayKey = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["RecipeImages:FoodiesFeed:AllowedImageHosts:0"] = FoodiesHost,
            ["RecipeImages:Search:Enabled"] = "true",
            ["RecipeImages:Search:Pixabay:AllowedImageHosts:0"] = "cdn.pixabay.com",
        };
        if (wikimediaEnabled is { } enabled)
        {
            values["RecipeImages:Search:Wikimedia:Enabled"] = enabled ? "true" : "false";
        }

        if (userAgent is not null)
        {
            values["RecipeImages:Search:Wikimedia:UserAgent"] = userAgent;
        }

        if (pixabayKey is not null)
        {
            values["RecipeImages:Search:Pixabay:ApiKey"] = pixabayKey;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static ServiceProvider Provider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRecipeImages(configuration);
        return services.BuildServiceProvider();
    }

    private static RecipeImageOptions Options(bool searchEnabled, bool wikimediaEnabled) => new()
    {
        FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [FoodiesHost] },
        Search = new PhotoSearchOptions
        {
            Enabled = searchEnabled,
            Wikimedia = new WikimediaOptions { Enabled = wikimediaEnabled },
        },
    };

    private static HttpResponseMessage ImageResponse() => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/jpeg") } },
    };

    [Fact]
    public void WhenWikimediaIsNotSwitchedOn_NoWikimediaSourceIsRegistered()
    {
        using var provider = Provider(Config(wikimediaEnabled: null));

        provider.GetServices<IPhotoSearchSource>().ShouldBeEmpty();
        provider.GetService<WikimediaPhotoSource>().ShouldBeNull();
    }

    [Fact]
    public void WhenWikimediaIsSwitchedOff_NoWikimediaSourceIsRegistered()
    {
        using var provider = Provider(Config(wikimediaEnabled: false));

        provider.GetServices<IPhotoSearchSource>().ShouldBeEmpty();
    }

    [Fact]
    public void WhenWikimediaIsSwitchedOn_ExactlyOneWikimediaSourceIsRegistered_WithNoKey()
    {
        using var provider = Provider(Config(wikimediaEnabled: true));

        var source = provider.GetServices<IPhotoSearchSource>().ShouldHaveSingleItem();
        source.Name.ShouldBe("wikimedia");
        source.ShouldBeOfType<WikimediaPhotoSource>();
    }

    [Fact]
    public void WithAPixabayKeyToo_BothSourcesAreRegistered()
    {
        using var provider = Provider(Config(wikimediaEnabled: true, pixabayKey: "test-key"));

        var names = provider.GetServices<IPhotoSearchSource>().Select(s => s.Name).ToList();

        names.Count.ShouldBe(2);
        names.ShouldContain("pixabay");
        names.ShouldContain("wikimedia");
    }

    [Fact]
    public void TheWikimediaClient_SendsTheConfiguredUserAgent()
    {
        using var provider = Provider(Config(wikimediaEnabled: true, userAgent: "FridgeForkTest/9.9 (test)"));

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(WikimediaPhotoSource.HttpClientName);

        client.DefaultRequestHeaders.UserAgent.ToString().ShouldContain("FridgeForkTest/9.9");
    }

    [Fact]
    public void TheWikimediaClient_SendsTheDefaultUserAgent_WhenNoneIsConfigured()
    {
        using var provider = Provider(Config(wikimediaEnabled: true));

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(WikimediaPhotoSource.HttpClientName);

        client.DefaultRequestHeaders.UserAgent.ToString().ShouldContain("FridgeForkImageBot/1.0");
    }

    [Fact]
    public void TheWikimediaClient_NameIsWikimedia()
    {
        WikimediaPhotoSource.HttpClientName.ShouldBe("wikimedia");
    }

    [Fact]
    public async Task ADownloadFromCommonsImages_IsRefused_WhenWikimediaIsOff()
    {
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), Options(searchEnabled: true, wikimediaEnabled: false));

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://" + CommonsImages + "/thumb/a.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task ADownloadFromCommonsImages_IsRefused_WhenSearchIsOff()
    {
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), Options(searchEnabled: false, wikimediaEnabled: true));

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://" + CommonsImages + "/thumb/a.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task ADownloadFromCommonsImages_IsAccepted_WhenSearchAndWikimediaAreOn()
    {
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), Options(searchEnabled: true, wikimediaEnabled: true));

        await using var stream = await downloader.DownloadAsync(new Uri("https://" + CommonsImages + "/thumb/a.jpg"), 1_000_000, TestContext.Current.CancellationToken);

        stream.Length.ShouldBe(3);
        handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task ADownloadFromAnotherHost_IsRefused_EvenWithWikimediaOn()
    {
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), Options(searchEnabled: true, wikimediaEnabled: true));

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://commons.wikimedia.org/wiki/File:A.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }
}
