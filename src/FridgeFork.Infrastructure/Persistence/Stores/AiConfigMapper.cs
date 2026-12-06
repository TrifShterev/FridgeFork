using System.Text.Json;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Entity ⇄ port record mapping for the AI configuration.</summary>
internal static class AiConfigMapper
{
    public static string ToJson(IReadOnlyList<string> values) => JsonSerializer.Serialize(values);

    private static IReadOnlyList<string> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static AiGlobalSettings ToConfig(AiSettings s) => new(
        s.AiEnabled, s.RequestsPerMinute, s.MaxRequestsPerDay, s.MaxRetryAttempts, s.RetryBaseDelay, s.MaxRetryDelay,
        s.AttemptTimeout, s.TotalTimeout, s.Temperature, s.MaxOutputTokens, s.BulkMaxOutputTokens, s.StructuredOutputs);

    public static AiModelConfig ToConfig(AiModel m) => new(
        m.Id, m.Provider, m.Slug, m.DisplayName, m.Enabled, m.Source, m.ContextLength,
        FromJson(m.InputModalitiesJson), FromJson(m.SupportedParametersJson),
        m.PromptPricePerMillionUsd, m.CompletionPricePerMillionUsd, m.ImagePriceUsd, m.RequestPriceUsd,
        m.BatchCapable, m.SendsTemperature, m.DisableReasoning, m.CreatedAt, m.RefreshedAt, m.RowVersion);

    public static AiFeatureRouteConfig ToConfig(AiFeatureRoute r) => new(
        r.Id, r.FeatureKey, r.Mode, r.Enabled, r.PrimaryModelId, r.FallbackModelId, r.AttemptTimeout, r.TotalTimeout,
        r.MaxRetries, r.TransientRetries, r.Temperature, r.MaxOutputTokens, r.StructuredOutputs, r.ImageFirst,
        r.DataCollectionDeny, r.Existing, r.UpdatedAt, r.UpdatedBy, r.RowVersion);

    public static AiModel ToEntity(AiModelConfig m) => new()
    {
        Id = m.Id,
        Provider = m.Provider,
        Slug = m.Slug,
        DisplayName = m.DisplayName,
        Enabled = m.Enabled,
        Source = m.Source,
        ContextLength = m.ContextLength,
        InputModalitiesJson = ToJson(m.InputModalities),
        SupportedParametersJson = ToJson(m.SupportedParameters),
        PromptPricePerMillionUsd = m.PromptPricePerMillionUsd,
        CompletionPricePerMillionUsd = m.CompletionPricePerMillionUsd,
        ImagePriceUsd = m.ImagePriceUsd,
        RequestPriceUsd = m.RequestPriceUsd,
        BatchCapable = m.BatchCapable,
        SendsTemperature = m.SendsTemperature,
        DisableReasoning = m.DisableReasoning,
        CreatedAt = m.CreatedAt,
        RefreshedAt = m.RefreshedAt,
    };

    public static AiFeatureRoute ToEntity(AiFeatureRouteConfig r) => new()
    {
        Id = r.Id,
        FeatureKey = r.FeatureKey,
        Mode = r.Mode,
        Enabled = r.Enabled,
        PrimaryModelId = r.PrimaryModelId,
        FallbackModelId = r.FallbackModelId,
        AttemptTimeout = r.AttemptTimeout,
        TotalTimeout = r.TotalTimeout,
        MaxRetries = r.MaxRetries,
        TransientRetries = r.TransientRetries,
        Temperature = r.Temperature,
        MaxOutputTokens = r.MaxOutputTokens,
        StructuredOutputs = r.StructuredOutputs,
        ImageFirst = r.ImageFirst,
        DataCollectionDeny = r.DataCollectionDeny,
        Existing = r.Existing,
        UpdatedAt = r.UpdatedAt,
        UpdatedBy = r.UpdatedBy,
    };
}
