using FridgeFork.Application.Translation;

namespace FridgeFork.Application.Vision;

/// <summary>
/// Reads one fridge photo and lists the food products a vision model can see (SnapMyFridge). The answer is a proposal:
/// names are generic English labels, never product ids, brands, weights, volumes or dates. Nothing in a result is trusted:
/// the names have passed <see cref="FridgeVisionResultValidator"/> and are plain text.
/// </summary>
public interface IFridgeVisionService
{
    /// <summary>
    /// Sends the image once to the vision model (and once more to the vision fallback model when the first answer is
    /// unusable). Throws <see cref="FridgeVisionUnavailableException"/> when no model gave a usable answer. The image bytes
    /// are never logged.
    /// </summary>
    Task<FridgeVisionResult> DetectAsync(FridgeVisionImage image, CancellationToken cancellationToken);
}

/// <summary>The (already validated, re-encoded, EXIF-free) photo to analyse.</summary>
public sealed record FridgeVisionImage(ReadOnlyMemory<byte> Bytes, string ContentType);

/// <summary><c>Model</c> is the model that gave the accepted answer; <c>Usage</c> adds up every call made, with cost in USD when the provider reported it.</summary>
public sealed record FridgeVisionResult(
    ScanImageQuality ImageQuality,
    IReadOnlyList<VisionItem> Items,
    string Model,
    bool FromFallback,
    AiUsage Usage,
    TimeSpan Elapsed);

public sealed record VisionItem(
    string Name,
    VisionCategory Category,
    DetectionConfidence Confidence,
    VisionEvidence Evidence,
    int VisibleCount);

/// <summary>Wire values (photo_issue): none, blurry, too_dark, no_food_visible, partly_visible.</summary>
public enum ScanImageQuality
{
    Ok = 0,
    Blurry = 1,
    TooDark = 2,
    NotFood = 3,
    PartlyVisible = 4,
}

/// <summary>Wire values: dairy_and_eggs, vegetables, fruit, meat_and_fish, pantry, drinks, other.</summary>
public enum VisionCategory
{
    DairyAndEggs = 0,
    Vegetables = 1,
    Fruit = 2,
    MeatAndFish = 3,
    Pantry = 4,
    Drinks = 5,
    Other = 6,
}

/// <summary>Wire values: high, medium, low.</summary>
public enum DetectionConfidence
{
    High = 0,
    Medium = 1,
    Low = 2,
}

/// <summary>Wire values: item_visible, label_readable, partly_hidden, packaging_only.</summary>
public enum VisionEvidence
{
    ItemVisible = 0,
    LabelReadable = 1,
    PartlyHidden = 2,
    PackagingOnly = 3,
}

/// <summary>No model produced a usable answer (provider failure, timeout, budget used up, or invalid output on the primary and the fallback). The API maps it to 503.</summary>
public sealed class FridgeVisionUnavailableException : Exception
{
    public FridgeVisionUnavailableException()
    {
    }

    public FridgeVisionUnavailableException(string message)
        : base(message)
    {
    }

    public FridgeVisionUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
