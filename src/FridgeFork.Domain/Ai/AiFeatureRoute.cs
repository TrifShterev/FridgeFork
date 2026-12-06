namespace FridgeFork.Domain.Ai;

/// <summary>Which model serves an AI feature, with optional per-feature overrides. Null values mean "use the global AiSettings value".</summary>
public class AiFeatureRoute
{
    public Guid Id { get; set; }

    /// <summary>One of <see cref="AiFeatureKeys"/> (unique, max 64).</summary>
    public string FeatureKey { get; set; } = string.Empty;

    public AiExecutionMode Mode { get; set; } = AiExecutionMode.Sync;

    public bool Enabled { get; set; } = true;

    public Guid PrimaryModelId { get; set; }

    public Guid? FallbackModelId { get; set; }

    public TimeSpan? AttemptTimeout { get; set; }

    public TimeSpan? TotalTimeout { get; set; }

    public int? MaxRetries { get; set; }

    public int? TransientRetries { get; set; }

    /// <summary>Null = use the global temperature.</summary>
    public double? Temperature { get; set; }

    public int? MaxOutputTokens { get; set; }

    public bool StructuredOutputs { get; set; } = true;

    public bool ImageFirst { get; set; }

    public bool DataCollectionDeny { get; set; }

    /// <summary>True for seeded assignments that keep the pre-existing behaviour until an admin changes them.</summary>
    public bool Existing { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
