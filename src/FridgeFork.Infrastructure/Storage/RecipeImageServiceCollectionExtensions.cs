using System.Net;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using FridgeFork.Infrastructure.Storage.PhotoSearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Storage;

/// <summary>The application-api DI seam for the recipe-photo backfill (<c>Infrastructure/Storage/FoodiesFeed</c> and <c>PhotoSearch</c>).</summary>
public static class RecipeImageServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything the recipe-photo backfill needs except the worker itself (the Api project hosts that) and the
    /// persistence port <c>IRecipeImageQueue</c> (domain-data): the <c>RecipeImages</c> options (checked at start-up), the
    /// "foodiesfeed" HTTP client with the standard resilience pipeline (retry with jitter, circuit breaker, timeouts) and the
    /// bot's User-Agent, the "photo-download" client (the same, but a 429 is not retried), the sitemap source, the downloader,
    /// the photo catalogue cache, the per-source download budget
    /// (singletons) and the handler (scoped). Each photo search source (<see cref="IPhotoSearchSource"/>) is registered only
    /// when it is configured: Pixabay with <c>RecipeImages:Search:Pixabay:ApiKey</c>, over the "pixabay" client; Wikimedia
    /// Commons (no key) with <c>RecipeImages:Search:Wikimedia:Enabled</c>, over the "wikimedia" client and its own User-Agent.
    /// Registering touches no network and no database. Needs <c>AddStorage()</c> (the image store and processor).
    /// </summary>
    public static IServiceCollection AddRecipeImages(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<RecipeImageOptions>()
            .Bind(configuration.GetSection(RecipeImageOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<RecipeImageOptions>, RecipeImageOptionsValidation>());
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RecipeImageOptions>>().Value);
        services.TryAddSingleton(TimeProvider.System);

        AddBotClient(services, FoodiesFeedSitemapSource.HttpClientName, retryTooManyRequests: true, BotUserAgent);

        // Image downloads: a 429 is not retried, so the worker can pause that photo's source at once. The downloader sends the
        // Wikimedia User-Agent per request for files on Wikimedia's image hosts.
        AddBotClient(services, HttpPhotoDownloader.HttpClientName, retryTooManyRequests: false, BotUserAgent);

        services.TryAddSingleton<IPhotoCatalogSource, FoodiesFeedSitemapSource>();
        services.TryAddSingleton<IPhotoDownloader, HttpPhotoDownloader>();
        services.TryAddSingleton<PhotoCatalogCache>();
        services.TryAddSingleton<PhotoSourceBudget>();
        services.TryAddScoped<BackfillRecipeImageHandler>();

        // Search sources: only the configured ones. The key is read here only to decide; the source reads it from the options.
        var pixabayKey = configuration[$"{RecipeImageOptions.SectionName}:Search:Pixabay:ApiKey"];
        if (!string.IsNullOrWhiteSpace(pixabayKey))
        {
            // No request logging on this client: the API key travels in the query string.
            AddBotClient(services, PixabayPhotoSource.HttpClientName, retryTooManyRequests: false, BotUserAgent).RemoveAllLoggers();
            services.TryAddSingleton<PixabayPhotoSource>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPhotoSearchSource, PixabayPhotoSource>(
                provider => provider.GetRequiredService<PixabayPhotoSource>()));
        }

        // Wikimedia Commons needs no key: it is registered when switched on.
        if (configuration.GetValue<bool>($"{RecipeImageOptions.SectionName}:Search:Wikimedia:Enabled"))
        {
            AddBotClient(services, WikimediaPhotoSource.HttpClientName, retryTooManyRequests: false, options => options.Search.Wikimedia.UserAgent);
            services.TryAddSingleton<WikimediaPhotoSource>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPhotoSearchSource, WikimediaPhotoSource>(
                provider => provider.GetRequiredService<WikimediaPhotoSource>()));
        }

        return services;
    }

    private static string BotUserAgent(RecipeImageOptions options) => options.FoodiesFeed.UserAgent;

    /// <summary>
    /// A named client for the photo bot: no client timeout (the resilience pipeline owns the time limits), the User-Agent
    /// chosen by <paramref name="userAgentOf"/>, at most 3 redirects, and the standard resilience handler with the FoodiesFeed
    /// request timeout. With <paramref name="retryTooManyRequests"/> false a 429 is neither retried nor counted by the circuit
    /// breaker, so the caller sees it at once and backs off itself.
    /// </summary>
    private static IHttpClientBuilder AddBotClient(
        IServiceCollection services,
        string name,
        bool retryTooManyRequests,
        Func<RecipeImageOptions, string> userAgentOf)
    {
        var builder = services.AddHttpClient(name, (provider, http) =>
            {
                http.Timeout = Timeout.InfiniteTimeSpan;
                var userAgent = userAgentOf(provider.GetRequiredService<IOptions<RecipeImageOptions>>().Value);
                if (!http.DefaultRequestHeaders.UserAgent.TryParseAdd(userAgent))
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("FridgeForkImageBot/1.0");
                }
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 3,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            });

        builder.AddStandardResilienceHandler()
            .Configure((resilience, provider) =>
            {
                var attempt = provider.GetRequiredService<IOptions<RecipeImageOptions>>().Value.FoodiesFeed.RequestTimeout;
                resilience.AttemptTimeout.Timeout = attempt;
                resilience.CircuitBreaker.SamplingDuration = attempt * 2;
                resilience.TotalRequestTimeout.Timeout = (attempt * (resilience.Retry.MaxRetryAttempts + 1)) + TimeSpan.FromSeconds(30);
                if (!retryTooManyRequests)
                {
                    resilience.Retry.ShouldHandle = args => ValueTask.FromResult(IsTransientButNotThrottled(args.Outcome));
                    resilience.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(IsTransientButNotThrottled(args.Outcome));
                }
            });

        return builder;
    }

    private static bool IsTransientButNotThrottled(Polly.Outcome<HttpResponseMessage> outcome) =>
        outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && HttpClientResiliencePredicates.IsTransient(outcome);

    private sealed class RecipeImageOptionsValidation : IValidateOptions<RecipeImageOptions>
    {
        public ValidateOptionsResult Validate(string? name, RecipeImageOptions options)
        {
            var errors = RecipeImageOptionsValidator.Validate(options);
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
