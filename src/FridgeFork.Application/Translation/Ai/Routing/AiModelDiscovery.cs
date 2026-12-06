namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>
/// A model the provider offers (one entry of OpenRouter's <c>GET /models</c>). Prices are per MILLION tokens (the provider sends
/// per token). <c>BatchCapable</c> is true when a <c>:batch</c> id is listed for this base slug (or this entry is that id).
/// Empty <c>InputModalities</c> / <c>SupportedParameters</c> mean the provider gave none (unknown).
/// </summary>
public sealed record AiCatalogueModel(
    string Slug,
    string Name,
    int? ContextLength,
    IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> SupportedParameters,
    decimal? PromptPricePerMillionUsd,
    decimal? CompletionPricePerMillionUsd,
    decimal? ImagePriceUsd,
    decimal? RequestPriceUsd,
    bool BatchCapable)
{
    public bool AcceptsImages => InputModalities.Contains("image", StringComparer.OrdinalIgnoreCase);

    public bool SupportsTemperature => SupportedParameters.Contains("temperature", StringComparer.OrdinalIgnoreCase);

    public bool SupportsReasoning => SupportedParameters.Contains("reasoning", StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Lists the models the provider offers. The real implementation reads <c>GET {BaseUrl}models</c> and caches it for an hour;
/// the fake (default provider) returns a fixed list. Implemented in <c>Infrastructure/Ai</c>.
/// </summary>
public interface IAiModelDiscovery
{
    /// <summary>The provider's models, from cache when fresh. <c>forceRefresh</c> skips the cache.</summary>
    Task<IReadOnlyList<AiCatalogueModel>> ListAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);

    /// <summary>One model by exact slug, or null when the provider does not list it (a model can only be added when listed).</summary>
    Task<AiCatalogueModel?> FindAsync(string slug, bool forceRefresh = false, CancellationToken cancellationToken = default);
}
