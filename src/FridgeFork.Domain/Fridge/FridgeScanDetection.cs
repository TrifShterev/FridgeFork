namespace FridgeFork.Domain.Fridge;

/// <summary>One item the AI reported in a scan, with how it was matched to the catalogue and what the user did with it.</summary>
public class FridgeScanDetection
{
    public Guid Id { get; set; }

    public Guid ScanId { get; set; }

    /// <summary>Order in the result list, from 0.</summary>
    public int Position { get; set; }

    /// <summary>The model's generic English label (at most 60 characters, plain text).</summary>
    public required string Label { get; set; }

    public DetectionCategory Category { get; set; }

    public DetectionConfidence Confidence { get; set; }

    public DetectionEvidence Evidence { get; set; }

    public int VisibleCount { get; set; }

    public DetectionMatchKind MatchKind { get; set; }

    public Guid? ProductId { get; set; }

    /// <summary>Up to three other candidate products, in rank order. Stored as one comma-separated column.</summary>
    public List<Guid> AlternativeProductIds { get; set; } = [];

    public DetectionReview Review { get; set; }

    /// <summary>Set by confirm; null until then.</summary>
    public DetectionOutcome? Outcome { get; set; }

    /// <summary>The product the user finally chose (may differ from <see cref="ProductId"/>); null if rejected.</summary>
    public Guid? FinalProductId { get; set; }
}

/// <summary>Mirror of the vision categories (same numeric values as Application <c>VisionCategory</c>).</summary>
public enum DetectionCategory
{
    DairyAndEggs = 0,
    Vegetables = 1,
    Fruit = 2,
    MeatAndFish = 3,
    Pantry = 4,
    Drinks = 5,
    Other = 6,
}

/// <summary>Same numeric values as Application <c>DetectionConfidence</c>.</summary>
public enum DetectionConfidence
{
    High = 0,
    Medium = 1,
    Low = 2,
}

/// <summary>Same numeric values as Application <c>VisionEvidence</c>.</summary>
public enum DetectionEvidence
{
    ItemVisible = 0,
    LabelReadable = 1,
    PartlyHidden = 2,
    PackagingOnly = 3,
}

public enum DetectionMatchKind
{
    Exact = 0,
    Synonym = 1,
    Generalised = 2,
    Fuzzy = 3,
    None = 4,
}

public enum DetectionReview
{
    Ready = 0,
    NeedsReview = 1,
    Unmatched = 2,
}

public enum DetectionOutcome
{
    Accepted = 0,
    Edited = 1,
    Rejected = 2,
}
