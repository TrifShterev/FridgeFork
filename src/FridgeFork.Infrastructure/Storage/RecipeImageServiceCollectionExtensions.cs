using FridgeFork.Application.RecipeImages;
using FridgeFork.Infrastructure.Storage.FoodiesFeed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Storage;

/// <summary>The application-api DI seam for the recipe-photo backfill (<c>Infrastructure/Storage/FoodiesFeed</c>).</summary>
public static class RecipeImageServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything the recipe-photo backfill needs except the worker itself (the Api project hosts that) and the
    /// persistence port <c>IRecipeImageQueue</c> (domain-data): the <c>RecipeImages</c> options (checked at start-up), the
    /// "foodiesfeed" HTTP client with the standard resilience pipeline (retry with jitter, circuit breaker, timeouts) and the
    /// bot's User-Agent, the sitemap source, the downloader, the photo catalogue cache (singletons) and the handler (scoped).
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

        services.AddHttpClient(FoodiesFeedSitemapSource.HttpClientName, (provider, http) =>
            {
                // The resilience pipeline owns the time limits.
                http.Timeout = Timeout.InfiniteTimeSpan;
                var userAgent = provider.GetRequiredService<IOptions<RecipeImageOptions>>().Value.FoodiesFeed.UserAgent;
                if (!http.DefaultRequestHeaders.UserAgent.TryParseAdd(userAgent))
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("FridgeForkImageBot/1.0");
                }
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 3,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddStandardResilienceHandler()
            .Configure((resilience, provider) =>
            {
                var attempt = provider.GetRequiredService<IOptions<RecipeImageOptions>>().Value.FoodiesFeed.RequestTimeout;
                resilience.AttemptTimeout.Timeout = attempt;
                resilience.CircuitBreaker.SamplingDuration = attempt * 2;
                resilience.TotalRequestTimeout.Timeout = (attempt * (resilience.Retry.MaxRetryAttempts + 1)) + TimeSpan.FromSeconds(30);
            });

        services.TryAddSingleton<IPhotoCatalogSource, FoodiesFeedSitemapSource>();
        services.TryAddSingleton<IPhotoDownloader, HttpPhotoDownloader>();
        services.TryAddSingleton<PhotoCatalogCache>();
        services.TryAddScoped<BackfillRecipeImageHandler>();

        return services;
    }

    private sealed class RecipeImageOptionsValidation : IValidateOptions<RecipeImageOptions>
    {
        public ValidateOptionsResult Validate(string? name, RecipeImageOptions options)
        {
            var errors = RecipeImageOptionsValidator.Validate(options);
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
