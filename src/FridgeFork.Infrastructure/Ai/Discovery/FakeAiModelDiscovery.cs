using FridgeFork.Application.Translation.Ai.Routing;

namespace FridgeFork.Infrastructure.Ai.Discovery;

/// <summary>
/// The offline <see cref="IAiModelDiscovery"/> used with <c>Ai:Provider=Fake</c> (tests, CI, local dev): a fixed list, no network.
/// It holds today's four models and a few extra ones, with realistic (but invented, not live) capabilities and prices, including models
/// that fail specific compatibility rules so the admin screens and tests have something to show:
/// <list type="bullet">
/// <item><c>mistralai/mistral-large-3</c>: an extra text model, with a <c>:batch</c> variant listed.</item>
/// <item><c>qwen/qwen3.5-vl-72b</c>: an extra model that accepts images.</item>
/// <item><c>vendor/legacy-text-8k</c>: no structured outputs and a short context (fails those two rules).</item>
/// <item><c>vendor/orphan-model:batch</c>: a <c>:batch</c> id whose base model is not listed.</item>
/// </list>
/// </summary>
public sealed class FakeAiModelDiscovery : IAiModelDiscovery
{
    private static readonly string[] Text = ["text"];
    private static readonly string[] TextImage = ["text", "image"];
    private static readonly string[] Full = ["max_tokens", "temperature", "response_format", "structured_outputs", "reasoning"];
    private static readonly string[] NoTemperature = ["max_tokens", "response_format", "structured_outputs", "reasoning"];

    public static IReadOnlyList<AiCatalogueModel> Models { get; } =
    [
        new("google/gemma-4-31b-it", "Google: Gemma 4 31B", 262_144, TextImage, Full, 0.13m, 0.40m, null, null, false),
        new("openai/gpt-6-luna-pro", "OpenAI: GPT-6 Luna Pro", 400_000, TextImage, NoTemperature, 1.25m, 10.00m, null, null, true),
        new("openai/gpt-6-luna-pro:batch", "OpenAI: GPT-6 Luna Pro (batch)", 400_000, TextImage, NoTemperature, 0.625m, 5.00m, null, null, true),
        new("google/gemini-3.5-flash-lite", "Google: Gemini 3.5 Flash Lite", 1_048_576, TextImage, Full, 0.10m, 0.40m, 0.0004m, null, false),
        new("mistralai/mistral-large-3", "Mistral: Large 3", 131_072, Text, Full, 0.50m, 1.50m, null, null, true),
        new("mistralai/mistral-large-3:batch", "Mistral: Large 3 (batch)", 131_072, Text, Full, 0.25m, 0.75m, null, null, true),
        new("qwen/qwen3.5-vl-72b", "Qwen: Qwen3.5 VL 72B", 131_072, TextImage, Full, 0.40m, 1.20m, 0.0006m, null, false),
        new("vendor/legacy-text-8k", "Vendor: Legacy Text 8k", 8_192, Text, ["max_tokens", "temperature"], 0.05m, 0.10m, null, null, false),
        new("vendor/orphan-model:batch", "Vendor: Orphan (batch)", 65_536, Text, Full, 0.20m, 0.60m, null, null, true),
    ];

    public Task<IReadOnlyList<AiCatalogueModel>> ListAsync(bool forceRefresh = false, CancellationToken cancellationToken = default) =>
        Task.FromResult(Models);

    public Task<AiCatalogueModel?> FindAsync(string slug, bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return Task.FromResult(Models.FirstOrDefault(model => string.Equals(model.Slug, slug, StringComparison.Ordinal)));
    }
}
