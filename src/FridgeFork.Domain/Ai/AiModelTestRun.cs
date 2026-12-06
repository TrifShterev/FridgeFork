namespace FridgeFork.Domain.Ai;

/// <summary>Result of an admin "test this model for this feature" run. Stores no prompt or response content.</summary>
public class AiModelTestRun
{
    public Guid Id { get; set; }

    public Guid ModelId { get; set; }

    public string FeatureKey { get; set; } = string.Empty;

    public bool Passed { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>Plain text, max 500.</summary>
    public string? ErrorDetail { get; set; }

    public int LatencyMs { get; set; }

    public int PromptTokens { get; set; }

    public int CompletionTokens { get; set; }

    public decimal CostUsd { get; set; }

    public double? IngredientAccuracy { get; set; }

    public Guid? ActorId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
