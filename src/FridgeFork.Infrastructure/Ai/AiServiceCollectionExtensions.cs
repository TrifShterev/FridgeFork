using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Gemini;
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
    /// Registers the AI layer: <see cref="ITranslationService"/>, <see cref="ICatalogueClassifier"/>, <see cref="IRecipeRewriter"/>, and the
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

        services.TryAddSingleton<IStructuredAiClient>(static provider =>
        {
            var options = provider.GetRequiredService<IOptions<AiOptions>>().Value;
            var logger = (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("FridgeFork.Infrastructure.Ai");
            if (options.Provider == AiProvider.Gemini)
            {
                LogProvider(logger, nameof(AiProvider.Gemini), options.Model ?? "(not set)");
                return provider.GetRequiredService<GeminiClient>();
            }

            LogProvider(logger, nameof(AiProvider.Fake), "none");
            return provider.GetRequiredService<FakeGeminiClient>();
        });

        services.TryAddSingleton<ITranslationService, TranslationService>();
        services.TryAddSingleton<ICatalogueClassifier, CatalogueClassifier>();
        services.TryAddSingleton<IRecipeRewriter, RecipeRewriter>();

        return services;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI provider: {Provider} (model {Model})")]
    private static partial void LogProvider(ILogger logger, string provider, string model);
}
