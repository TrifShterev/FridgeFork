namespace FridgeFork.Domain.Ai;

/// <summary>Global AI settings. Always exactly one row with <see cref="Id"/> = 1.</summary>
public class AiSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Kill switch: false stops every AI call.</summary>
    public bool AiEnabled { get; set; } = true;

    public int RequestsPerMinute { get; set; }

    public int MaxRequestsPerDay { get; set; }

    public int MaxRetryAttempts { get; set; }

    public TimeSpan RetryBaseDelay { get; set; }

    public TimeSpan MaxRetryDelay { get; set; }

    public TimeSpan AttemptTimeout { get; set; }

    public TimeSpan TotalTimeout { get; set; }

    public double Temperature { get; set; }

    public int MaxOutputTokens { get; set; }

    public int BulkMaxOutputTokens { get; set; }

    public bool StructuredOutputs { get; set; } = true;

    /// <summary>Incremented on every change to settings, models or routes; readers use it to refresh caches.</summary>
    public long ConfigVersion { get; set; }

    public DateTimeOffset SeededAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
