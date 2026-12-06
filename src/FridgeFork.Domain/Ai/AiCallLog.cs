namespace FridgeFork.Domain.Ai;

/// <summary>One AI provider call (or an aggregated batch). Holds no user id and no prompt or response content.</summary>
public class AiCallLog
{
    public long Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string FeatureKey { get; set; } = string.Empty;

    public AiExecutionMode Mode { get; set; }

    public AiCallTier Tier { get; set; }

    public string RequestedModel { get; set; } = string.Empty;

    public string? ServedModel { get; set; }

    public AiCallOutcome Outcome { get; set; }

    public int? HttpStatus { get; set; }

    public int PromptTokens { get; set; }

    public int CompletionTokens { get; set; }

    public int ReasoningTokens { get; set; }

    public int CachedTokens { get; set; }

    public decimal CostUsd { get; set; }

    public bool CostEstimated { get; set; }

    public int LatencyMs { get; set; }

    public string? BatchId { get; set; }

    /// <summary>Batch rows aggregate many items.</summary>
    public int ItemCount { get; set; } = 1;

    public AiCallSource Source { get; set; }
}
