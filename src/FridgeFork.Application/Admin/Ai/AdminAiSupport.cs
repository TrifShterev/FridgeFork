using System.Text.Json;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Admin.Ai;

/// <summary>
/// A configuration change that the rules refuse (HTTP 422): a compatibility error, a model new to the route without a
/// passing test, an unknown model id or a slug the provider's catalogue does not list. <see cref="Issues"/> carries the
/// compatibility findings when there are any.
/// </summary>
public sealed class AiConfigRejectedException : Exception
{
    public AiConfigRejectedException(string code, string message, IReadOnlyList<AiConfigRejection> errors, IReadOnlyList<AiCompatibilityIssueDto>? issues = null)
        : base(message)
    {
        Code = code;
        Errors = errors;
        Issues = issues ?? [];
    }

    public AiConfigRejectedException()
        : this(AiAdminProblemCodes.ModelIncompatible, "The AI configuration change was refused.", [])
    {
    }

    public AiConfigRejectedException(string message)
        : this(AiAdminProblemCodes.ModelIncompatible, message, [])
    {
    }

    public AiConfigRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = AiAdminProblemCodes.ModelIncompatible;
        Errors = [];
        Issues = [];
    }

    /// <summary>One of <see cref="AiAdminProblemCodes"/>.</summary>
    public string Code { get; }

    /// <summary>The field errors (camelCase field name and an English message).</summary>
    public IReadOnlyList<AiConfigRejection> Errors { get; }

    /// <summary>Every compatibility finding of the proposal (errors and warnings), or empty.</summary>
    public IReadOnlyList<AiCompatibilityIssueDto> Issues { get; }
}

/// <summary>One refused field of <see cref="AiConfigRejectedException"/>.</summary>
/// <param name="Field">The camelCase request field, e.g. <c>primaryModelId</c>.</param>
/// <param name="Message">English explanation.</param>
public sealed record AiConfigRejection(string Field, string Message);

/// <summary>The AI configuration or the provider's model catalogue cannot be read right now (HTTP 503).</summary>
public sealed class AiAdminUnavailableException : Exception
{
    public AiAdminUnavailableException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public AiAdminUnavailableException()
        : this(AiAdminProblemCodes.ConfigUnavailable, "The AI configuration is unavailable.")
    {
    }

    public AiAdminUnavailableException(string message)
        : this(AiAdminProblemCodes.ConfigUnavailable, message)
    {
    }

    public AiAdminUnavailableException(string message, Exception innerException)
        : this(AiAdminProblemCodes.ConfigUnavailable, message, innerException)
    {
    }

    /// <summary><see cref="AiAdminProblemCodes.ConfigUnavailable"/> or <see cref="AiAdminProblemCodes.CatalogueUnavailable"/>.</summary>
    public string Code { get; }
}

/// <summary>A RowVersion on the wire: standard base64 (8 bytes for SQL Server <c>rowversion</c>).</summary>
public static class AiRowVersion
{
    private const int MaxBytes = 16;

    public static string Encode(byte[] rowVersion)
    {
        ArgumentNullException.ThrowIfNull(rowVersion);
        return Convert.ToBase64String(rowVersion);
    }

    public static bool TryDecode(string? value, out byte[] rowVersion)
    {
        rowVersion = [];
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[48];
        if (!Convert.TryFromBase64String(value.Trim(), buffer, out var written) || written == 0 || written > MaxBytes)
        {
            return false;
        }

        rowVersion = buffer[..written].ToArray();
        return true;
    }
}

/// <summary>Shared reads, mappings and rules of the AI Management handlers.</summary>
internal static class AiAdmin
{
    /// <summary>How long a passing model test allows an assignment (owner decision: 7 days).</summary>
    public static readonly TimeSpan TestValidity = TimeSpan.FromDays(7);

    private const int MaxAuditLength = 4_000;
    private const int MaxSupportedParametersJson = 1_900;
    private const int MaxInputModalitiesJson = 380;

    /// <summary>
    /// The configuration as stored. The first admin read on an empty database seeds it through the router (the API seeds
    /// from its effective options); 503 <c>ai-config-unavailable</c> when it still cannot be read.
    /// </summary>
    public static async Task<AiConfigSnapshot> LoadAsync(IAiConfigStore store, IAiRouteProvider router, CancellationToken cancellationToken)
    {
        var snapshot = await store.LoadAsync(cancellationToken);
        if (snapshot is not null)
        {
            return snapshot;
        }

        router.Invalidate();
        await router.GetSettingsAsync(cancellationToken);
        return await store.LoadAsync(cancellationToken)
            ?? throw new AiAdminUnavailableException(AiAdminProblemCodes.ConfigUnavailable, "The AI configuration has not been seeded and could not be read.");
    }

    public static AiFeatureRouteConfig RouteOf(AiConfigSnapshot snapshot, string featureKey) =>
        snapshot.Routes.FirstOrDefault(r => string.Equals(r.FeatureKey, featureKey, StringComparison.Ordinal))
        ?? throw new EntityNotFoundException("AiFeature", featureKey);

    public static AiModelConfig ModelOf(AiConfigSnapshot snapshot, Guid modelId) =>
        snapshot.Models.FirstOrDefault(m => m.Id == modelId) ?? throw new EntityNotFoundException("AiModel", modelId.ToString());

    // ---------------------------------------------------------------- Mapping

    public static AiSettingsDto ToDto(AiGlobalSettings s) => new(
        s.AiEnabled,
        s.RequestsPerMinute,
        s.MaxRequestsPerDay,
        s.MaxRetryAttempts,
        Ms(s.RetryBaseDelay),
        Ms(s.MaxRetryDelay),
        Ms(s.AttemptTimeout),
        Ms(s.TotalTimeout),
        s.Temperature,
        s.MaxOutputTokens,
        s.BulkMaxOutputTokens,
        s.StructuredOutputs);

    public static AiGlobalSettings ToSettings(UpdateAiSettingsRequest r) => new(
        r.AiEnabled,
        r.RequestsPerMinute,
        r.MaxRequestsPerDay,
        r.MaxRetryAttempts,
        TimeSpan.FromMilliseconds(r.RetryBaseDelayMs),
        TimeSpan.FromMilliseconds(r.MaxRetryDelayMs),
        TimeSpan.FromMilliseconds(r.AttemptTimeoutMs),
        TimeSpan.FromMilliseconds(r.TotalTimeoutMs),
        r.Temperature,
        r.MaxOutputTokens,
        r.BulkMaxOutputTokens,
        r.StructuredOutputs);

    public static AiModelRefDto Ref(AiModelConfig model) => new(model.Id, model.Slug, model.DisplayName, model.Enabled);

    public static AiModelPricingDto Pricing(decimal? prompt, decimal? completion, decimal? image, decimal? request) =>
        new(prompt, completion, image, request);

    public static AiModelCapabilitiesDto Capabilities(int? contextLength, IReadOnlyList<string> modalities, IReadOnlyList<string> parameters) => new(
        contextLength,
        modalities,
        parameters,
        modalities.Contains("image", StringComparer.OrdinalIgnoreCase),
        parameters.Contains("structured_outputs", StringComparer.OrdinalIgnoreCase)
            || parameters.Contains("response_format", StringComparer.OrdinalIgnoreCase),
        modalities.Count > 0 || parameters.Count > 0);

    public static AiModelTestRunDto ToDto(AiModelTestRun run, DateTimeOffset now)
    {
        var validUntil = run.CreatedAt + TestValidity;
        return new AiModelTestRunDto(
            run.Id,
            run.ModelId,
            run.FeatureKey,
            run.Passed,
            run.ErrorCode,
            run.ErrorDetail,
            run.LatencyMs,
            run.PromptTokens,
            run.CompletionTokens,
            run.CostUsd,
            run.IngredientAccuracy,
            run.ActorId,
            run.CreatedAt,
            validUntil,
            run.Passed && validUntil > now);
    }

    public static AiUsageRowDto ToDto(AiUsageRow row) => new(
        row.Key,
        row.Calls,
        row.Items,
        row.PromptTokens,
        row.CompletionTokens,
        row.ReasoningTokens,
        row.CachedTokens,
        row.CostUsd,
        row.Errors,
        Rate(row.Errors, row.Calls),
        [.. row.ErrorsByOutcome.OrderBy(pair => pair.Key).Select(pair => new AiOutcomeCountDto(pair.Key, pair.Value))],
        row.Fallbacks,
        Rate(row.Fallbacks, row.Calls),
        row.P50LatencyMs,
        row.P95LatencyMs);

    public static AiFeatureUsageSummaryDto Summary(AiUsageRow? row)
    {
        if (row is null || row.Calls == 0)
        {
            return new AiFeatureUsageSummaryDto(0, 0, 0, 0, 0, 1, row?.CostUsd ?? 0m, null);
        }

        var errorRate = Rate(row.Errors, row.Calls);
        return new AiFeatureUsageSummaryDto(
            row.Calls, row.Errors, errorRate, row.Fallbacks, Rate(row.Fallbacks, row.Calls), 1 - errorRate, row.CostUsd, row.P95LatencyMs);
    }

    public static AiCompatibilityIssueDto ToDto(AiCompatibilityIssue issue) => new(
        issue.Code,
        issue.Severity,
        issue.Message,
        issue.Role switch
        {
            "primary" => AiModelRole.Primary,
            "fallback" => AiModelRole.Fallback,
            _ => null,
        },
        issue.Slug);

    public static AiFeatureDto ToDto(AiConfigSnapshot snapshot, AiFeatureRouteConfig route, AiUsageRow? last24h)
    {
        var info = AiFeatureCatalog.Find(route.FeatureKey);
        var models = snapshot.Models.ToDictionary(m => m.Id);
        var primary = models.TryGetValue(route.PrimaryModelId, out var p)
            ? Ref(p)
            : new AiModelRefDto(route.PrimaryModelId, string.Empty, string.Empty, false);
        AiModelRefDto? fallback = route.FallbackModelId is { } fallbackId
            ? models.TryGetValue(fallbackId, out var f) ? Ref(f) : new AiModelRefDto(fallbackId, string.Empty, string.Empty, false)
            : null;

        var settings = snapshot.Settings;
        var resolved = AiRouteResolver.Resolve(snapshot, route.FeatureKey);
        var batch = route.Mode == AiExecutionMode.Batch;
        var attempt = route.AttemptTimeout ?? settings.AttemptTimeout;
        var total = route.TotalTimeout ?? settings.TotalTimeout;
        var maxRetries = route.MaxRetries ?? settings.MaxRetryAttempts;
        var parameters = new AiFeatureParametersDto(
            MsOrNull(route.AttemptTimeout),
            Ms(attempt),
            MsOrNull(route.TotalTimeout),
            Ms(total),
            Ms(resolved?.CallTimeout ?? total),
            route.MaxRetries,
            maxRetries,
            route.TransientRetries,
            route.TransientRetries ?? maxRetries,
            route.Temperature,
            route.Temperature ?? settings.Temperature,
            route.MaxOutputTokens,
            route.MaxOutputTokens ?? (batch ? settings.BulkMaxOutputTokens : settings.MaxOutputTokens),
            route.StructuredOutputs,
            settings.StructuredOutputs && route.StructuredOutputs,
            route.ImageFirst,
            route.DataCollectionDeny);

        var canBeEnabled = info?.CanBeEnabled ?? false;
        return new AiFeatureDto(
            route.FeatureKey,
            route.Mode,
            info?.UserFacing ?? false,
            info?.NeedsImage ?? false,
            info?.MinContextLength ?? 0,
            canBeEnabled,
            !canBeEnabled,
            info is { Canary: not AiCanaryKind.None },
            route.Enabled,
            route.Enabled && settings.AiEnabled,
            primary,
            fallback,
            parameters,
            route.Existing,
            route.UpdatedAt,
            route.UpdatedBy,
            AiRowVersion.Encode(route.RowVersion),
            Summary(last24h));
    }

    // ---------------------------------------------------------------- Assignment rules

    /// <summary>The compatibility findings of a proposed route.</summary>
    public static IReadOnlyList<AiCompatibilityIssueDto> Check(
        string featureKey, bool enabled, AiModelConfig primary, AiModelConfig? fallback, bool structuredOutputs) =>
        [.. AiCompatibilityChecker.Check(new AiCompatibilityInput(featureKey, enabled, primary, fallback, structuredOutputs)).Select(ToDto)];

    /// <summary>
    /// The "test before activation" status of one model on a proposed route: a model that is not on the current route in any
    /// role needs a passing test for this feature within 7 days. Models already on the route (seeded <c>Existing</c> ones
    /// included) are exempt.
    /// </summary>
    public static async Task<AiModelTestStatusDto> TestStatusAsync(
        IAiModelTestStore tests,
        AiFeatureRouteConfig current,
        AiModelConfig model,
        AiModelRole role,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var onRoute = current.PrimaryModelId == model.Id || current.FallbackModelId == model.Id;
        var passing = await tests.GetLatestPassingAsync(model.Id, current.FeatureKey, now - TestValidity, cancellationToken);
        var latest = passing is null ? null : ToDto(passing, now);
        return new AiModelTestStatusDto(model.Id, model.Slug, role, !onRoute, !onRoute, latest, onRoute || latest is not null);
    }

    /// <summary>Resolves a model id from a request body, or refuses it (422 <c>ai-model-unknown</c>).</summary>
    public static AiModelConfig RequireModel(AiConfigSnapshot snapshot, Guid modelId, string field) =>
        snapshot.Models.FirstOrDefault(m => m.Id == modelId)
        ?? throw new AiConfigRejectedException(
            AiAdminProblemCodes.ModelUnknown,
            "The model is not registered.",
            [new AiConfigRejection(field, $"'{field}' is not a registered model.")]);

    // ---------------------------------------------------------------- Catalogue snapshot

    /// <summary>The capability lists of a catalogue entry, capped to what the model row stores.</summary>
    public static IReadOnlyList<string> CapList(IReadOnlyList<string> values, int maxJsonLength)
    {
        var result = new List<string>(values.Count);
        foreach (var value in values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.Ordinal))
        {
            result.Add(value);
            if (JsonSerializer.Serialize(result).Length > maxJsonLength)
            {
                result.RemoveAt(result.Count - 1);
                break;
            }
        }

        return result;
    }

    public static IReadOnlyList<string> Modalities(AiCatalogueModel model) => CapList(model.InputModalities, MaxInputModalitiesJson);

    public static IReadOnlyList<string> Parameters(AiCatalogueModel model) => CapList(model.SupportedParameters, MaxSupportedParametersJson);

    public static string Name(string? name, string slug)
    {
        var value = string.IsNullOrWhiteSpace(name) ? slug : name.Trim();
        return value.Length <= AiAdminRules.MaxDisplayNameLength ? value : value[..AiAdminRules.MaxDisplayNameLength];
    }

    // ---------------------------------------------------------------- Audit

    /// <summary>
    /// Before/after JSON of the changed fields only, at most 4,000 characters (when the values are too long, only the names
    /// of the changed fields). Never put secrets in the field lists.
    /// </summary>
    public static string ChangeDetails(IReadOnlyDictionary<string, object?> before, IReadOnlyDictionary<string, object?> after, IReadOnlyDictionary<string, object?>? extra = null)
    {
        var changed = after.Keys
            .Where(key => !before.TryGetValue(key, out var old) || !Equals(Normalize(old), Normalize(after[key])))
            .ToList();
        var details = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                details[key] = value;
            }
        }

        details["before"] = changed.ToDictionary(key => key, key => before.GetValueOrDefault(key), StringComparer.Ordinal);
        details["after"] = changed.ToDictionary(key => key, key => after[key], StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(details);
        if (json.Length <= MaxAuditLength)
        {
            return json;
        }

        details.Remove("before");
        details.Remove("after");
        details["changed"] = changed;
        details["truncated"] = true;
        json = JsonSerializer.Serialize(details);
        return json.Length <= MaxAuditLength ? json : JsonSerializer.Serialize(new { truncated = true, changedCount = changed.Count });
    }

    /// <summary>The JSON of a set of fields (add/remove), at most 4,000 characters.</summary>
    public static string Details(IReadOnlyDictionary<string, object?> fields)
    {
        var json = JsonSerializer.Serialize(fields);
        if (json.Length <= MaxAuditLength)
        {
            return json;
        }

        var slim = fields.Where(pair => pair.Value is not IEnumerable<string>).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        slim["truncated"] = true;
        json = JsonSerializer.Serialize(slim);
        return json.Length <= MaxAuditLength ? json : JsonSerializer.Serialize(new { truncated = true });
    }

    public static Dictionary<string, object?> Fields(AiGlobalSettings s) => new(StringComparer.Ordinal)
    {
        ["aiEnabled"] = s.AiEnabled,
        ["requestsPerMinute"] = s.RequestsPerMinute,
        ["maxRequestsPerDay"] = s.MaxRequestsPerDay,
        ["maxRetryAttempts"] = s.MaxRetryAttempts,
        ["retryBaseDelayMs"] = Ms(s.RetryBaseDelay),
        ["maxRetryDelayMs"] = Ms(s.MaxRetryDelay),
        ["attemptTimeoutMs"] = Ms(s.AttemptTimeout),
        ["totalTimeoutMs"] = Ms(s.TotalTimeout),
        ["temperature"] = s.Temperature,
        ["maxOutputTokens"] = s.MaxOutputTokens,
        ["bulkMaxOutputTokens"] = s.BulkMaxOutputTokens,
        ["structuredOutputs"] = s.StructuredOutputs,
    };

    public static Dictionary<string, object?> Fields(AiFeatureRouteConfig r, IReadOnlyDictionary<Guid, AiModelConfig> models) => new(StringComparer.Ordinal)
    {
        ["enabled"] = r.Enabled,
        ["primary"] = models.TryGetValue(r.PrimaryModelId, out var p) ? p.Slug : r.PrimaryModelId.ToString(),
        ["fallback"] = r.FallbackModelId is { } f ? models.TryGetValue(f, out var fm) ? fm.Slug : f.ToString() : null,
        ["attemptTimeoutMs"] = MsOrNull(r.AttemptTimeout),
        ["totalTimeoutMs"] = MsOrNull(r.TotalTimeout),
        ["maxRetries"] = r.MaxRetries,
        ["transientRetries"] = r.TransientRetries,
        ["temperature"] = r.Temperature,
        ["maxOutputTokens"] = r.MaxOutputTokens,
        ["structuredOutputs"] = r.StructuredOutputs,
        ["imageFirst"] = r.ImageFirst,
        ["dataCollectionDeny"] = r.DataCollectionDeny,
        ["existing"] = r.Existing,
    };

    public static Dictionary<string, object?> Fields(AiModelConfig m) => new(StringComparer.Ordinal)
    {
        ["slug"] = m.Slug,
        ["displayName"] = m.DisplayName,
        ["provider"] = m.Provider,
        ["enabled"] = m.Enabled,
        ["source"] = m.Source.ToString(),
        ["contextLength"] = m.ContextLength,
        ["inputModalities"] = m.InputModalities,
        ["supportedParameters"] = m.SupportedParameters,
        ["promptPricePerMillionUsd"] = m.PromptPricePerMillionUsd,
        ["completionPricePerMillionUsd"] = m.CompletionPricePerMillionUsd,
        ["imagePriceUsd"] = m.ImagePriceUsd,
        ["requestPriceUsd"] = m.RequestPriceUsd,
        ["batchCapable"] = m.BatchCapable,
        ["sendsTemperature"] = m.SendsTemperature,
        ["disableReasoning"] = m.DisableReasoning,
    };

    public static void ThrowUnlessOk<T>(AiStoreResult<T> result, string entity, string id)
    {
        switch (result.Status)
        {
            case AiStoreStatus.Ok:
                return;
            case AiStoreStatus.NotFound:
                throw new EntityNotFoundException(entity, id);
            case AiStoreStatus.InUse:
                throw new StateConflictException(AiAdminProblemCodes.ModelInUse, "The model is assigned to a feature; reassign it first.");
            case AiStoreStatus.Duplicate:
                throw new StateConflictException(AiAdminProblemCodes.ModelExists, "A model with this slug is already registered.");
            default:
                throw new StateConflictException(AiAdminProblemCodes.ConfigChanged, "The item was changed by someone else; reload it and try again.");
        }
    }

    public static int Ms(TimeSpan value) => (int)Math.Clamp(Math.Round(value.TotalMilliseconds), 0, int.MaxValue);

    public static int? MsOrNull(TimeSpan? value) => value is { } v ? Ms(v) : null;

    public static double Rate(long part, long whole) => whole <= 0 ? 0 : Math.Round((double)part / whole, 4);

    /// <summary>Lists compare by content in the audit diff.</summary>
    private static object? Normalize(object? value) =>
        value is IEnumerable<string> list ? string.Join("\u001f", list) : value;
}
