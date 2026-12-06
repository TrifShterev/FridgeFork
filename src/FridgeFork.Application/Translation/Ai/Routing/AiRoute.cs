using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>
/// A model as the request builder and the cost estimate see it: the slug to send, the per-model request flags, and the prices.
/// <c>Id</c> is null for a model that is not in the registry (a seed-only, in-memory route).
/// </summary>
public sealed record AiRouteModel(
    Guid? Id,
    string Slug,
    bool SendsTemperature,
    bool DisableReasoning,
    decimal? PromptPricePerMillionUsd = null,
    decimal? CompletionPricePerMillionUsd = null,
    decimal? RequestPriceUsd = null);

/// <summary>
/// One feature resolved from the configuration snapshot: everything a client needs for a call, with the global settings
/// already merged in. Immutable; a new snapshot gives new instances.
/// </summary>
/// <remarks><list type="bullet">
/// <item><c>AiEnabled</c>: The global kill switch is off when false: no feature may call the provider.</item>
/// <item><c>Primary</c>: The model of the first attempt.</item>
/// <item><c>Fallback</c>: The one-shot fallback model, or null when none or equal to the primary.</item>
/// <item><c>AttemptTimeout</c>: One HTTP attempt.</item>
/// <item><c>CallTimeout</c>: One model call with its retries (the resilience pipeline's outer timeout). For a user-facing feature at most half of <c>OverallBudget</c> (never below one attempt).</item>
/// <item><c>OverallBudget</c>: User-facing features only: one deadline for primary plus fallback together. Null otherwise.</item>
/// <item><c>MaxRetries</c>: The route's maximum retry attempts (route value, else the global one).</item>
/// <item><c>TransientRetries</c>: The retries the pipeline applies to 408/429/5xx/network/timeout (route <c>TransientRetries</c>, else <c>MaxRetries</c>).</item>
/// <item><c>Temperature</c>: Sent unless the model's <c>SendsTemperature</c> is false.</item>
/// <item><c>MaxOutputTokens</c>: The cap on output tokens per call (a request's own hint is capped by it).</item>
/// </list></remarks>
public sealed record AiRoute(
    string FeatureKey,
    AiExecutionMode Mode,
    bool Enabled,
    bool AiEnabled,
    AiRouteModel Primary,
    AiRouteModel? Fallback,
    TimeSpan AttemptTimeout,
    TimeSpan CallTimeout,
    TimeSpan? OverallBudget,
    int MaxRetries,
    int TransientRetries,
    double Temperature,
    int MaxOutputTokens,
    bool StructuredOutputs,
    bool ImageFirst,
    bool DataCollectionDeny,
    bool Existing,
    bool UserFacing,
    bool NeedsImage)
{
    /// <summary>True when the feature is switched on and the global kill switch is off.</summary>
    public bool IsAvailable => Enabled && AiEnabled;

    /// <summary>The route's model for a slug (case-insensitive), or null when the slug is neither the primary nor the fallback.</summary>
    public AiRouteModel? FindModel(string slug)
    {
        if (string.Equals(Primary.Slug, slug, StringComparison.OrdinalIgnoreCase))
        {
            return Primary;
        }

        return Fallback is not null && string.Equals(Fallback.Slug, slug, StringComparison.OrdinalIgnoreCase) ? Fallback : null;
    }
}

/// <summary>
/// The in-memory view of the AI configuration. Implemented in <c>Infrastructure/Ai</c> (lazy load, a version check every 30 s,
/// the last good snapshot kept when the database fails). Methods are asynchronous only because the very first call loads
/// the snapshot; afterwards they complete synchronously from memory and never query the database per AI call.
/// </summary>
public interface IAiRouteProvider
{
    /// <summary>The route of a feature key (any key, batch or sync). Never null: an unknown key throws <see cref="ArgumentOutOfRangeException"/>.</summary>
    ValueTask<AiRoute> GetRouteAsync(string featureKey, CancellationToken cancellationToken = default);

    /// <summary>The synchronous route of a task.</summary>
    ValueTask<AiRoute> GetRouteAsync(AiTask task, CancellationToken cancellationToken = default);

    /// <summary>The route of a batch feature (<c>bulk-translate</c> or <c>bulk-shop-hints</c>).</summary>
    ValueTask<AiRoute> GetBatchRouteAsync(string featureKey, CancellationToken cancellationToken = default);

    /// <summary>The global settings of the current snapshot.</summary>
    ValueTask<AiGlobalSettings> GetSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Marks the snapshot stale, so the next call reloads it. Call after this instance's own configuration write.</summary>
    void Invalidate();
}
