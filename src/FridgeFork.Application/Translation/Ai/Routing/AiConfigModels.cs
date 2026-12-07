using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>The global AI settings (the single <c>AiSettings</c> row).</summary>
public sealed record AiGlobalSettings(
    bool AiEnabled,
    int RequestsPerMinute,
    int MaxRequestsPerDay,
    int MaxRetryAttempts,
    TimeSpan RetryBaseDelay,
    TimeSpan MaxRetryDelay,
    TimeSpan AttemptTimeout,
    TimeSpan TotalTimeout,
    double Temperature,
    int MaxOutputTokens,
    int BulkMaxOutputTokens,
    bool StructuredOutputs);

/// <summary>One registered model (an <c>AiModel</c> row) with its capability and price snapshot.</summary>
public sealed record AiModelConfig(
    Guid Id,
    string Provider,
    string Slug,
    string DisplayName,
    bool Enabled,
    AiModelSource Source,
    int? ContextLength,
    IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> SupportedParameters,
    decimal? PromptPricePerMillionUsd,
    decimal? CompletionPricePerMillionUsd,
    decimal? ImagePriceUsd,
    decimal? RequestPriceUsd,
    bool BatchCapable,
    bool SendsTemperature,
    bool DisableReasoning,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RefreshedAt,
    byte[] RowVersion)
{
    /// <summary>True when the provider listed the capability data (an empty list means "unknown", so no rule is enforced on it).</summary>
    public bool InputModalitiesKnown => InputModalities.Count > 0;

    public bool SupportedParametersKnown => SupportedParameters.Count > 0;
}

/// <summary>One feature's route (an <c>AiFeatureRoute</c> row). Null values mean "use the global setting".</summary>
public sealed record AiFeatureRouteConfig(
    Guid Id,
    string FeatureKey,
    AiExecutionMode Mode,
    bool Enabled,
    Guid PrimaryModelId,
    Guid? FallbackModelId,
    TimeSpan? AttemptTimeout,
    TimeSpan? TotalTimeout,
    int? MaxRetries,
    int? TransientRetries,
    double? Temperature,
    int? MaxOutputTokens,
    bool StructuredOutputs,
    bool ImageFirst,
    bool DataCollectionDeny,
    bool Existing,
    DateTimeOffset UpdatedAt,
    Guid? UpdatedBy,
    byte[] RowVersion);

/// <summary>
/// Everything the router needs, loaded in one read: the settings, every model and every route. <c>ConfigVersion</c> is
/// <c>AiSettings.ConfigVersion</c>, which every write bumps.
/// </summary>
public sealed record AiConfigSnapshot(
    AiGlobalSettings Settings,
    IReadOnlyList<AiModelConfig> Models,
    IReadOnlyList<AiFeatureRouteConfig> Routes,
    long ConfigVersion,
    DateTimeOffset SeededAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// One audit row written in the same transaction as a configuration write. Application-level, so the store does not depend
/// on the Api. <c>DetailsJson</c> holds at most 4,000 characters (before/after values, no secrets).
/// </summary>
public sealed record AiAuditEntry(Guid? ActorId, string Action, string TargetType, string? TargetId, string? Ip, string? DetailsJson);

public enum AiStoreStatus
{
    Ok = 0,
    NotFound = 1,

    /// <summary>The RowVersion no longer matches: someone else changed the row. Reload and retry (HTTP 409).</summary>
    Conflict = 2,

    /// <summary>The model is assigned to a feature, so it cannot be disabled or removed (409 <c>ai-model-in-use</c>).</summary>
    InUse = 3,

    /// <summary>A model with this slug already exists.</summary>
    Duplicate = 4,
}

public sealed record AiStoreResult<T>(AiStoreStatus Status, T? Value = default)
{
    public bool IsOk => Status == AiStoreStatus.Ok;

    public static AiStoreResult<T> Ok(T value) => new(AiStoreStatus.Ok, value);

    public static AiStoreResult<T> Fail(AiStoreStatus status) => new(status);
}

/// <summary>A new model row. <c>Source</c> is always <see cref="AiModelSource.Added"/>.</summary>
public sealed record AiModelCreate(
    string Provider,
    string Slug,
    string DisplayName,
    bool Enabled,
    int? ContextLength,
    IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> SupportedParameters,
    decimal? PromptPricePerMillionUsd,
    decimal? CompletionPricePerMillionUsd,
    decimal? ImagePriceUsd,
    decimal? RequestPriceUsd,
    bool BatchCapable,
    bool SendsTemperature,
    bool DisableReasoning);

/// <summary>A partial model update. Null leaves a value as it is. <c>Refreshed</c> true stamps <c>RefreshedAt</c> (the capability snapshot was re-read).</summary>
public sealed record AiModelUpdate(
    string? DisplayName = null,
    bool? Enabled = null,
    int? ContextLength = null,
    IReadOnlyList<string>? InputModalities = null,
    IReadOnlyList<string>? SupportedParameters = null,
    decimal? PromptPricePerMillionUsd = null,
    decimal? CompletionPricePerMillionUsd = null,
    decimal? ImagePriceUsd = null,
    decimal? RequestPriceUsd = null,
    bool? BatchCapable = null,
    bool? SendsTemperature = null,
    bool? DisableReasoning = null,
    bool Refreshed = false);

/// <summary>
/// A full route update (every field is written as given: null clears an override). Setting a model or changing
/// <c>Enabled</c> clears the <c>Existing</c> flag when the models changed.
/// </summary>
public sealed record AiRouteUpdate(
    bool Enabled,
    Guid PrimaryModelId,
    Guid? FallbackModelId,
    TimeSpan? AttemptTimeout,
    TimeSpan? TotalTimeout,
    int? MaxRetries,
    int? TransientRetries,
    double? Temperature,
    int? MaxOutputTokens,
    bool StructuredOutputs,
    bool ImageFirst,
    bool DataCollectionDeny,
    Guid? ActorId);

/// <summary>A full settings update.</summary>
public sealed record AiSettingsUpdate(AiGlobalSettings Settings, Guid? ActorId);

/// <summary>
/// Persistence port of the AI configuration, implemented by domain-data. Every write bumps <c>AiSettings.ConfigVersion</c>
/// and writes the optional audit entry in the same transaction. The router reads through it lazily and optionally: when no
/// implementation is registered (unit tests, the benchmark, hosts without persistence) the AI layer works from its options.
/// </summary>
public interface IAiConfigStore
{
    /// <summary>Loads the whole configuration, or null when the tables are empty (nothing seeded yet).</summary>
    Task<AiConfigSnapshot?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads only <c>AiSettings.ConfigVersion</c> (one cheap query), or null when nothing is seeded.</summary>
    Task<long?> GetConfigVersionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the seed in one transaction when no settings row exists, with an <c>AuditLogs</c> row "ai.config.seeded" (no actor).
    /// Returns true when it seeded, false when rows already existed (nothing is written then). Safe against two instances racing.
    /// </summary>
    Task<bool> SeedIfEmptyAsync(AiConfigSnapshot seed, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts route rows for features that have none (a feature added after the database was seeded). Idempotent by feature key:
    /// an existing row is never touched, and settings and models are not changed. Bumps <c>ConfigVersion</c> and writes one audit row
    /// ("ai.config.routes-added", no actor) only when it inserted something. Returns the number inserted. The default does nothing,
    /// so a store without the method keeps working (the router then resolves such a feature from the options).
    /// </summary>
    Task<int> AddMissingRoutesAsync(IReadOnlyList<AiFeatureRouteConfig> routes, CancellationToken cancellationToken = default) => Task.FromResult(0);

    Task<AiStoreResult<AiModelConfig>> AddModelAsync(AiModelCreate model, AiAuditEntry? audit, CancellationToken cancellationToken = default);

    /// <summary>Updates a model. <c>expectedRowVersion</c> null skips the concurrency check. Disabling a model that a route uses returns <see cref="AiStoreStatus.InUse"/>.</summary>
    Task<AiStoreResult<AiModelConfig>> UpdateModelAsync(
        Guid modelId,
        AiModelUpdate update,
        byte[]? expectedRowVersion,
        AiAuditEntry? audit,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a model. A model used by any route (primary or fallback) returns <see cref="AiStoreStatus.InUse"/>.</summary>
    Task<AiStoreResult<bool>> RemoveModelAsync(Guid modelId, AiAuditEntry? audit, CancellationToken cancellationToken = default);

    /// <summary>Updates one feature's route with optimistic concurrency on its RowVersion (a mismatch returns <see cref="AiStoreStatus.Conflict"/>).</summary>
    Task<AiStoreResult<AiFeatureRouteConfig>> UpdateRouteAsync(
        string featureKey,
        AiRouteUpdate update,
        byte[] expectedRowVersion,
        AiAuditEntry? audit,
        CancellationToken cancellationToken = default);

    Task<AiStoreResult<AiGlobalSettings>> UpdateSettingsAsync(
        AiSettingsUpdate update,
        AiAuditEntry? audit,
        CancellationToken cancellationToken = default);
}
