namespace FridgeFork.Domain.Fridge;

/// <summary>
/// One SnapMyFridge photo scan: the audit and quota ledger plus the history of what the AI proposed. The photo itself is never
/// stored, only its SHA-256. Rows are purged after 90 days and cascade with the user.
/// </summary>
public class FridgeScan
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public FridgeScanStatus Status { get; set; }

    /// <summary>SHA-256 of the re-encoded image (32 bytes), used for the 24-hour duplicate lookup.</summary>
    public required byte[] ImageSha256 { get; set; }

    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    public ScanImageQuality ImageQuality { get; set; }

    /// <summary>Model that gave the accepted answer; null while Processing or when every model failed.</summary>
    public string? Model { get; set; }

    public bool FromFallback { get; set; }

    public int PromptTokens { get; set; }

    public int CompletionTokens { get; set; }

    public decimal? CostUsd { get; set; }

    public int LatencyMs { get; set; }

    /// <summary>Short machine code of the failure (for example <c>provider-unavailable</c>); null unless Failed.</summary>
    public string? FailureCode { get; set; }

    /// <summary>False for failed scans and for the poor-photo allowance; only true rows count toward the daily limit.</summary>
    public bool CountsTowardQuota { get; set; }

    /// <summary>The client's Idempotency-Key (at most 64 characters).</summary>
    public string? ClientKey { get; set; }

    public DateTime? ConfirmedAt { get; set; }

    public List<FridgeScanDetection> Detections { get; set; } = [];
}

public enum FridgeScanStatus
{
    Processing = 0,
    Completed = 1,
    Confirmed = 2,
    Discarded = 3,
    Failed = 4,
}

/// <summary>Mirror of the vision <c>photo_issue</c> values. Same numeric values as the Application enum <c>ScanImageQuality</c> (None = Ok, NoFoodVisible = NotFood).</summary>
public enum ScanImageQuality
{
    None = 0,
    Blurry = 1,
    TooDark = 2,
    NoFoodVisible = 3,
    PartlyVisible = 4,
}
