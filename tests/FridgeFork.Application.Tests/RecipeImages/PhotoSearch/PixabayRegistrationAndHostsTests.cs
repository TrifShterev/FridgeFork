using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using FridgeFork.Infrastructure.Storage.PhotoSearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The DI seam of the photo search sources (only a configured source is registered) and the download allow list that
/// decides which Pixabay image hosts the downloader may fetch. No network: the downloader is tested over a canned handler.
/// </summary>
public sealed class PixabayRegistrationAndHostsTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";
    private const string PixabayCdn = "cdn.pixabay.com";

    private static IConfiguration Config(string? key, bool searchEnabled = true) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RecipeImages:FoodiesFeed:AllowedImageHosts:0"] = FoodiesHost,
            ["RecipeImages:Search:Enabled"] = searchEnabled ? "true" : "false",
            ["RecipeImages:Search:Pixabay:AllowedImageHosts:0"] = PixabayCdn,
            ["RecipeImages:Search:Pixabay:ApiKey"] = key,
        })
        .Build();

    private static ServiceProvider Provider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRecipeImages(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void WithNoKey_NoPhotoSearchSourceIsRegistered()
    {
        using var provider = Provider(Config(key: null));

        provider.GetServices<IPhotoSearchSource>().ShouldBeEmpty();
        provider.GetService<PixabayPhotoSource>().ShouldBeNull();
    }

    [Fact]
    public void WithABlankKey_NoPhotoSearchSourceIsRegistered()
    {
        using var provider = Provider(Config(key: "   "));

        provider.GetServices<IPhotoSearchSource>().ShouldBeEmpty();
    }

    [Fact]
    public void WithAKey_ExactlyOnePixabaySourceIsRegistered()
    {
        using var provider = Provider(Config(key: "test-key"));

        var source = provider.GetServices<IPhotoSearchSource>().ShouldHaveSingleItem();
        source.Name.ShouldBe("pixabay");
        source.ShouldBeOfType<PixabayPhotoSource>();
    }

    [Fact]
    public void WithAKey_ThePhotoBudgetIsRegisteredAsOneSingleton()
    {
        using var provider = Provider(Config(key: "test-key"));

        var first = provider.GetRequiredService<PhotoSourceBudget>();

        provider.GetRequiredService<PhotoSourceBudget>().ShouldBeSameAs(first);
    }

    [Fact]
    public async Task Downloads_FromAPixabayHost_AreRefused_WhenSearchIsOff()
    {
        var options = Options(searchEnabled: false, key: "test-key");
        var handler = new CannedHandler(_ => CannedHandler.Json("unused"));
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://" + PixabayCdn + "/photo/a.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task Downloads_FromAPixabayHost_AreRefused_WhenNoKeyIsSet()
    {
        var options = Options(searchEnabled: true, key: null);
        var handler = new CannedHandler(_ => CannedHandler.Json("unused"));
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://" + PixabayCdn + "/photo/a.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    [Fact]
    public async Task Downloads_FromAPixabayHost_AreAccepted_WhenSearchIsOnAndTheKeyIsSet()
    {
        var options = Options(searchEnabled: true, key: "test-key");
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await using var stream = await downloader.DownloadAsync(new Uri("https://" + PixabayCdn + "/photo/a.jpg"), 1_000_000, TestContext.Current.CancellationToken);

        stream.Length.ShouldBe(3);
        handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task Downloads_FromAFoodiesFeedHost_AreAlwaysAccepted()
    {
        var options = Options(searchEnabled: false, key: null);
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await using var stream = await downloader.DownloadAsync(new Uri("https://" + FoodiesHost + "/legacy/masters/a.jpg"), 1_000_000, TestContext.Current.CancellationToken);

        stream.Length.ShouldBe(3);
        handler.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task AnUnlistedPixabayHost_IsRefused_EvenWhenSearchIsOn()
    {
        var options = Options(searchEnabled: true, key: "test-key");
        var handler = new CannedHandler(_ => ImageResponse());
        var downloader = new HttpPhotoDownloader(new CannedClientFactory(handler), options);

        await Should.ThrowAsync<PhotoDownloadException>(() =>
            downloader.DownloadAsync(new Uri("https://pixabay.com/photo/a.jpg"), 1_000_000, TestContext.Current.CancellationToken));

        handler.Requests.ShouldBe(0);
    }

    private static RecipeImageOptions Options(bool searchEnabled, string? key)
    {
        var options = new RecipeImageOptions
        {
            FoodiesFeed = new FoodiesFeedOptions { AllowedImageHosts = [FoodiesHost] },
            Search = new PhotoSearchOptions
            {
                Enabled = searchEnabled,
                Pixabay = new PixabayOptions { ApiKey = key, AllowedImageHosts = [PixabayCdn] },
            },
        };
        return options;
    }

    private static HttpResponseMessage ImageResponse() => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/jpeg") } },
    };
}
