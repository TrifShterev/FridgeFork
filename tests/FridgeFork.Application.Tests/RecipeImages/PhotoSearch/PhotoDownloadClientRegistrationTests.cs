using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The resilience pipeline of the image-download clients, with the real <c>AddRecipeImages</c> registration and a stub in
/// place of the network (the primary handler). The "photo-download" client does not retry a 429 (it is handed back at once
/// so the worker can pause the source) but still retries other transient failures; the "foodiesfeed" client keeps retrying
/// a 429. Retry delays are shrunk so the tests stay fast.
/// </summary>
public sealed class PhotoDownloadClientRegistrationTests
{
    private const string FoodiesHost = "pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev";

    private static readonly Uri Image = new($"https://{FoodiesHost}/legacy/masters/pizza.jpg");

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RecipeImages:FoodiesFeed:AllowedImageHosts:0"] = FoodiesHost,
        })
        .Build();

    /// <summary>
    /// The registration with the named client's primary handler replaced by <paramref name="stub"/>. Added after
    /// <c>AddRecipeImages</c>, so it wins over the registration's own primary handler; the resilience handler still wraps it.
    /// </summary>
    private static ServiceProvider Provider(string clientName, CannedHandler stub)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRecipeImages(Config());
        services.AddHttpClient(clientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        services.Configure<HttpStandardResilienceOptions>(clientName, options =>
        {
            options.Retry.MaxRetryAttempts = 2;
            options.Retry.Delay = TimeSpan.FromMilliseconds(1);
            options.Retry.UseJitter = false;
        });
        return services.BuildServiceProvider();
    }

    private static HttpRequestMessage Get() => new(HttpMethod.Get, Image);

    [Fact]
    public async Task ThePhotoDownloadClient_DoesNotRetryA429()
    {
        var stub = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var provider = Provider(HttpPhotoDownloader.HttpClientName, stub);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpPhotoDownloader.HttpClientName);

        using var response = await client.SendAsync(Get(), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        stub.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task ThePhotoDownloadClient_StillRetriesATransientServerError()
    {
        var stub = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var provider = Provider(HttpPhotoDownloader.HttpClientName, stub);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpPhotoDownloader.HttpClientName);

        using var response = await client.SendAsync(Get(), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        stub.Requests.ShouldBeGreaterThan(1, "a 503 is transient and keeps the standard retry");
    }

    [Fact]
    public async Task TheFoodiesFeedClient_StillRetriesA429()
    {
        var stub = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var provider = Provider(FoodiesFeedSitemapSource.HttpClientName, stub);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(FoodiesFeedSitemapSource.HttpClientName);

        using var response = await client.SendAsync(Get(), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        stub.Requests.ShouldBeGreaterThan(1, "the sitemap client keeps retrying a 429 (only image downloads do not)");
    }

    [Fact]
    public void TheFoodiesFeedClientName_IsFoodiesFeed_AndThePhotoDownloadClientName_IsPhotoDownload()
    {
        FoodiesFeedSitemapSource.HttpClientName.ShouldBe("foodiesfeed");
        HttpPhotoDownloader.HttpClientName.ShouldBe("photo-download");
    }

    [Fact]
    public void ThePhotoDownloadClient_SendsTheFoodiesFeedBotAgentByDefault()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRecipeImages(Config());
        using var provider = services.BuildServiceProvider();

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpPhotoDownloader.HttpClientName);

        client.DefaultRequestHeaders.UserAgent.ToString().ShouldContain("FridgeForkImageBot/1.0");
    }
}
