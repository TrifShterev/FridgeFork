using FridgeFork.Infrastructure.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Importer.Pipeline;

/// <summary>Console logging and the AI banner shared by the AI verbs.</summary>
internal static class ImporterLogging
{
    /// <summary>
    /// Prints warnings and errors (AI fallbacks, failed batch submits) as single lines on stderr-free stdout.
    /// HttpClient request logging is pinned to Warning, so request lines (and headers) are never printed.
    /// </summary>
    public static IServiceCollection AddImporterConsoleLogging(this IServiceCollection services) =>
        services.AddLogging(b => b
            .ClearProviders()
            .AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.TimestampFormat = "HH:mm:ss ";
            })
            .SetMinimumLevel(LogLevel.Warning)
            .AddFilter("System.Net.Http", LogLevel.Warning)
            .AddFilter("Microsoft.Extensions.Http", LogLevel.Warning));

    public static string OpenRouterBanner(AiOptions ai)
    {
        var o = ai.OpenRouter;
        var bulkFallback = string.IsNullOrWhiteSpace(o.BulkFallbackModel) ? "none" : o.BulkFallbackModel;
        return $"AI provider: OpenRouter, bulk model {o.EffectiveBulkModel} (fallback {bulkFallback}), instant model {o.InstantModel}, classification model {o.ClassificationModel}, fallback model {o.FallbackModel ?? "none"}. REAL CALLS: cap {o.MaxRequestsPerDay:N0} billable requests per run, {o.RequestsPerMinute} per minute.";
    }
}
