using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.ShopHints;
using FridgeFork.Application.Vision;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Gemini;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Polly;

namespace FridgeFork.Infrastructure.Ai;

/// <summary>The ai-integration DI seam.</summary>
public static partial class AiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the AI layer: <see cref="ITranslationService"/>, <see cref="ICatalogueClassifier"/>,
    /// <see cref="IUserRecipeTranslator"/> (language check plus instant translation of user recipes),
    /// <see cref="IRecipePhotoPicker"/> (stock photo choice for the recipe image backfill),
    /// <see cref="IRecipeStructurer"/> (English ingredient lines and recipe fields, for the English CSV import), and the
    /// <see cref="IStructuredAiClient"/> chosen by <c>Ai:Provider</c>. Fake is the default; Gemini is used only when
    /// configured explicitly.
    /// <para>
    /// Registration never throws and never reads a key or calls the network, so build-time OpenAPI generation is safe.
    /// Options are validated at host start (<c>ValidateOnStart</c>). Every service is a singleton, and every
    /// registration uses TryAdd, so tests can replace any of them before or after calling this method.
    /// </para>
    /// </summary>
    public static IServiceCollection AddAi(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddLogging();
        services.AddOptions<AiOptions>()
            .Bind(configuration.GetSection(AiOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AiOptions>, AiOptionsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(TranslationGlossary.Default);

        // Clients. Both are registered; only the selected one is ever constructed.
        services.TryAddSingleton<FakeGeminiClient>();
        services.TryAddSingleton<GeminiRequestGate>();
        services.TryAddSingleton<GeminiClient>();
        services.TryAddTransient<GeminiQuotaHandler>();

        // Pipeline, from outermost to innermost: total timeout, then retry, then per-attempt timeout, then the gate
        // (pacing and daily cap per attempt). It is built lazily, so the Fake provider never builds it.
        var gemini = services.AddHttpClient(GeminiClient.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders([GeminiClient.ApiKeyHeader]);
        gemini.AddResilienceHandler("gemini", static (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
            pipeline.AddTimeout(options.TotalTimeout);
            pipeline.AddRetry(GeminiRetryPolicy.CreateOptions(options));
            pipeline.AddTimeout(options.AttemptTimeout);
        });
        gemini.AddHttpMessageHandler<GeminiQuotaHandler>();

        // The instant user-recipe path runs inside the user's HTTP request, so it has its own client with tighter timeouts
        // (Ai:Gemini:UserRecipe:*). Same pipeline and gate as above; Gemini has no fallback model, so the whole budget is one call's.
        var geminiUserRecipe = services.AddHttpClient(GeminiClient.UserRecipeHttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders([GeminiClient.ApiKeyHeader]);
        geminiUserRecipe.AddResilienceHandler("gemini-user-recipe", static (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
            pipeline.AddTimeout(options.UserRecipe.TotalTimeout);
            pipeline.AddRetry(GeminiRetryPolicy.CreateOptions(options));
            pipeline.AddTimeout(options.UserRecipe.AttemptTimeout);
        });
        geminiUserRecipe.AddHttpMessageHandler<GeminiQuotaHandler>();

        // OpenRouter. Same pipeline order as Gemini. Chat completions and batch reads share the normal transient retry.
        // Batch submit has its own named client that retries only 429, so a lost response cannot create a second billed batch.
        services.TryAddSingleton<OpenRouterRequestGate>();
        services.TryAddSingleton<OpenRouterClient>();
        services.TryAddSingleton<OpenRouterBatchClient>();
        services.TryAddTransient<OpenRouterQuotaHandler>();
        foreach (var clientName in new[] { OpenRouterClient.HttpClientName, OpenRouterBatchClient.SubmitHttpClientName })
        {
            var isSubmit = clientName == OpenRouterBatchClient.SubmitHttpClientName;
            var openRouter = services.AddHttpClient(clientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
                .RedactLoggedHeaders([OpenRouterHttp.AuthorizationHeader]);
            openRouter.AddResilienceHandler(clientName, (pipeline, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<IOptions<AiOptions>>().Value.OpenRouter;
                pipeline.AddTimeout(options.TotalTimeout);
                pipeline.AddRetry(isSubmit
                    ? OpenRouterRetryPolicy.CreateSubmitOptions(options)
                    : OpenRouterRetryPolicy.CreateTransientOptions(options));
                pipeline.AddTimeout(options.AttemptTimeout);
            });
            openRouter.AddHttpMessageHandler<OpenRouterQuotaHandler>();
        }

        // The instant user-recipe path runs inside the user's HTTP request, so it has its own client with tighter timeouts
        // (Ai:OpenRouter:UserRecipe:*). One model call (retries included) may use at most half of the overall budget, so a
        // hung primary model still leaves the fallback model time; AiCallBudget bounds primary plus fallback together.
        var openRouterUserRecipe = services.AddHttpClient(OpenRouterClient.UserRecipeHttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders([OpenRouterHttp.AuthorizationHeader]);
        openRouterUserRecipe.AddResilienceHandler(OpenRouterClient.UserRecipeHttpClientName, static (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<AiOptions>>().Value.OpenRouter;
            var budget = options.UserRecipe;
            var perModelCall = TimeSpan.FromTicks(Math.Min(budget.TotalTimeout.Ticks, Math.Max(budget.TotalTimeout.Ticks / 2, budget.AttemptTimeout.Ticks)));
            pipeline.AddTimeout(perModelCall);
            pipeline.AddRetry(OpenRouterRetryPolicy.CreateTransientOptions(options));
            pipeline.AddTimeout(budget.AttemptTimeout);
        });
        openRouterUserRecipe.AddHttpMessageHandler<OpenRouterQuotaHandler>();

        // Fridge vision runs inside the user's scan request: its own client, 20 s per attempt, 45 s for primary plus fallback,
        // one transient retry (Ai:OpenRouter:Vision:*). One model call (retries included) may use at most half the budget.
        var openRouterVision = services.AddHttpClient(OpenRouterClient.VisionHttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders([OpenRouterHttp.AuthorizationHeader]);
        openRouterVision.AddResilienceHandler(OpenRouterClient.VisionHttpClientName, static (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<AiOptions>>().Value.OpenRouter;
            var budget = options.Vision;
            var perModelCall = TimeSpan.FromTicks(Math.Min(budget.TotalTimeout.Ticks, Math.Max(budget.TotalTimeout.Ticks / 2, budget.AttemptTimeout.Ticks)));
            pipeline.AddTimeout(perModelCall);
            pipeline.AddRetry(OpenRouterRetryPolicy.CreateVisionOptions(options));
            pipeline.AddTimeout(budget.AttemptTimeout);
        });
        openRouterVision.AddHttpMessageHandler<OpenRouterQuotaHandler>();

        services.TryAddSingleton<IStructuredAiClient>(static provider =>
        {
            var options = provider.GetRequiredService<IOptions<AiOptions>>().Value;
            var logger = (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("FridgeFork.Infrastructure.Ai");
            switch (options.Provider)
            {
                case AiProvider.Gemini:
                    LogProvider(logger, nameof(AiProvider.Gemini), options.Model ?? "(not set)");
                    return provider.GetRequiredService<GeminiClient>();
                case AiProvider.OpenRouter:
                    LogProvider(logger, nameof(AiProvider.OpenRouter), options.OpenRouter.InstantModel);
                    return provider.GetRequiredService<OpenRouterClient>();
                default:
                    LogProvider(logger, nameof(AiProvider.Fake), "none");
                    return provider.GetRequiredService<FakeGeminiClient>();
            }
        });

        services.TryAddSingleton<FakeAiBatchClient>();
        services.TryAddSingleton<UnavailableAiBatchClient>();
        services.TryAddSingleton<IAiBatchClient>(static provider =>
        {
            var options = provider.GetRequiredService<IOptions<AiOptions>>().Value;
            var logger = (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("FridgeFork.Infrastructure.Ai");
            switch (options.Provider)
            {
                case AiProvider.OpenRouter:
                    LogBatchProvider(logger, nameof(AiProvider.OpenRouter), options.OpenRouter.EffectiveBulkModel);
                    return provider.GetRequiredService<OpenRouterBatchClient>();
                case AiProvider.Gemini:
                    LogBatchProvider(logger, nameof(AiProvider.Gemini), "no batch API");
                    return provider.GetRequiredService<UnavailableAiBatchClient>();
                default:
                    LogBatchProvider(logger, nameof(AiProvider.Fake), "none");
                    return provider.GetRequiredService<FakeAiBatchClient>();
            }
        });

        services.TryAddSingleton<ITranslationService, TranslationService>();
        services.TryAddSingleton<IUserRecipeTranslator, UserRecipeTranslator>();
        services.TryAddSingleton<IBatchTranslationService, BatchTranslationService>();
        services.TryAddSingleton<ICatalogueClassifier, CatalogueClassifier>();
        services.TryAddSingleton<IShopHintDrafter, ShopHintDrafter>();
        services.TryAddSingleton<IRecipePhotoPicker, RecipePhotoPicker>();
        services.TryAddSingleton<IRecipeStructurer, RecipeStructurer>();
        services.TryAddSingleton<IFridgeVisionService, FridgeVisionService>();

        return services;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI provider: {Provider} (model {Model})")]
    private static partial void LogProvider(ILogger logger, string provider, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI batch provider: {Provider} (model {Model})")]
    private static partial void LogBatchProvider(ILogger logger, string provider, string model);
}
