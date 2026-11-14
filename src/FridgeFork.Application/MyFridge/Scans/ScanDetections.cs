using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.Matching;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.MyFridge.Scans;

/// <summary>
/// The pure SnapMyFridge rules (plan section 11): catalogue resolution of each AI item, merging of items that resolve to the
/// same product, the review state, and the visible-count suggestion. No I/O.
/// </summary>
public static class ScanDetections
{
    /// <summary>The longest stored label.</summary>
    public const int MaxLabelLength = 60;

    /// <summary>The highest visible count kept.</summary>
    public const int MaxVisibleCount = 20;

    /// <summary>
    /// Ready only when the confidence is High, the match Exact or Synonym, and the evidence is not packaging only; any other
    /// match is NeedsReview; no match is Unmatched.
    /// </summary>
    public static DetectionReview ReviewOf(DetectionConfidence confidence, DetectionMatchKind kind, DetectionEvidence evidence) => kind switch
    {
        DetectionMatchKind.None => DetectionReview.Unmatched,
        DetectionMatchKind.Exact or DetectionMatchKind.Synonym
            when confidence == DetectionConfidence.High && evidence != DetectionEvidence.PackagingOnly => DetectionReview.Ready,
        _ => DetectionReview.NeedsReview,
    };

    /// <summary>
    /// The one-tap quantity suggestion: the visible count when the product is matched, seen with High confidence and the
    /// count is 1–12; otherwise null. Never applied automatically.
    /// </summary>
    public static int? SuggestedCount(DetectionConfidence confidence, int visibleCount, Guid? productId) =>
        productId is not null && confidence == DetectionConfidence.High && visibleCount is >= 1 and <= SnapFridgeRules.MaxSuggestedCount
            ? visibleCount
            : null;

    /// <summary>
    /// Resolves every item and merges items that resolve to the same product (unmatched ones: the same folded label). Of a
    /// merged group the item with the highest confidence wins (then the better match kind, then the earlier item); its
    /// label, category and evidence are kept. Counts add up (at most 20) only when every item of the group was countable
    /// (count &gt; 0); otherwise the count is 0. Alternatives are the union of the group's, without the chosen product, at
    /// most 3. Positions follow the order of each group's first item. Detection ids come from <paramref name="newId"/>.
    /// </summary>
    public static IReadOnlyList<NewScanDetection> Build(
        IReadOnlyList<Vision.VisionItem> items,
        IProductNameResolver resolver,
        Func<Guid> newId)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(newId);

        var resolved = items
            .Select((item, index) => (Item: item, Index: index, Resolution: resolver.Resolve(item.Name, item.Category)))
            .ToList();

        var groups = resolved
            .GroupBy(r => r.Resolution.Best is { } best ? "p:" + best.Id.ToString("N") : "l:" + ProductNameKeys.Key(r.Item.Name), StringComparer.Ordinal)
            .Select(g => g.ToList())
            .OrderBy(g => g.Min(r => r.Index))
            .ToList();

        var detections = new List<NewScanDetection>(groups.Count);
        foreach (var group in groups)
        {
            var winner = group
                .OrderBy(r => (int)r.Item.Confidence)
                .ThenBy(r => (int)r.Resolution.Kind)
                .ThenBy(r => r.Index)
                .First();

            var counts = group.Select(r => Math.Clamp(r.Item.VisibleCount, 0, MaxVisibleCount)).ToList();
            var visibleCount = counts.All(c => c > 0) ? Math.Min(MaxVisibleCount, counts.Sum()) : 0;

            var best = winner.Resolution.Best;
            var alternatives = group
                .SelectMany(r => r.Resolution.Alternatives)
                .Where(p => best is null || p.Id != best.Id)
                .Select(p => p.Id)
                .Distinct()
                .Take(ProductNameResolver.MaxAlternatives)
                .ToList();

            var confidence = ToDomain(winner.Item.Confidence);
            var evidence = ToDomain(winner.Item.Evidence);
            var kind = best is null ? DetectionMatchKind.None : winner.Resolution.Kind;
            var label = winner.Item.Name.Trim();
            if (label.Length > MaxLabelLength)
            {
                label = label[..MaxLabelLength];
            }

            detections.Add(new NewScanDetection(
                newId(),
                detections.Count,
                label,
                ToDomain(winner.Item.Category),
                confidence,
                evidence,
                visibleCount,
                kind,
                best?.Id,
                alternatives,
                ReviewOf(confidence, kind, evidence)));
        }

        return detections;
    }

    /// <summary>The DTO of a stored scan, with names in <paramref name="language"/> and fridge flags from <paramref name="fridge"/>.</summary>
    public static FridgeScanDto ToDto(
        FridgeScanRecord scan,
        CatalogueData catalogue,
        Language language,
        IReadOnlyDictionary<Guid, FridgeItemRecord> fridge,
        ScanQuotaDto quota,
        bool repeated)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(fridge);
        ArgumentNullException.ThrowIfNull(quota);

        var detections = scan.Detections
            .OrderBy(d => d.Position)
            .Select(d => ToDto(d, catalogue, language, fridge))
            .ToList();

        return new FridgeScanDto(
            scan.Id,
            scan.Status,
            Utc.From(scan.CreatedAt),
            scan.ImageQuality,
            detections,
            quota,
            Utc.From(scan.ConfirmedAt),
            repeated);
    }

    /// <summary>
    /// The quota DTO for <paramref name="nowUtc"/> over the rolling 24-hour window: <c>usedToday</c> = scans counted in the
    /// last 24 hours, <c>resetsAt</c> = the oldest of them + 24 h (now + 24 h when none is counted).
    /// </summary>
    public static ScanQuotaDto Quota(int? dailyLimit, ScanUsage usage, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return new ScanQuotaDto(
            dailyLimit,
            usage.UsedInWindow,
            dailyLimit is { } limit ? Math.Max(0, limit - usage.UsedInWindow) : null,
            Utc.From(SnapFridgeRules.ResetsAt(usage.OldestCountedInWindow, nowUtc)));
    }

    private static ScanDetectionDto ToDto(
        ScanDetectionRecord detection,
        CatalogueData catalogue,
        Language language,
        IReadOnlyDictionary<Guid, FridgeItemRecord> fridge)
    {
        var product = Product(detection.ProductId, catalogue, language);
        var match = product is null || detection.MatchKind == DetectionMatchKind.None
            ? null
            : new ScanProductMatchDto(product, detection.MatchKind);
        List<ProductDto> alternatives =
        [
            .. detection.AlternativeProductIds
                .Select(id => Product(id, catalogue, language))
                .OfType<ProductDto>()
                .Take(ProductNameResolver.MaxAlternatives),
        ];

        var fridgeProduct = detection.FinalProductId ?? detection.ProductId;
        var inFridge = fridgeProduct is { } id && fridge.TryGetValue(id, out var item) ? item : null;
        var currentQuantity = inFridge is null || inFridge.Quantity is { Unit: Unit.Unspecified, Amount: null }
            ? null
            : QuantityDto.From(inFridge.Quantity);

        return new ScanDetectionDto(
            detection.Id,
            detection.Label,
            detection.Category,
            detection.Confidence,
            detection.Evidence,
            detection.Review,
            match,
            alternatives,
            SuggestedCount(detection.Confidence, detection.VisibleCount, match?.Product.Id),
            inFridge is not null,
            currentQuantity,
            detection.Outcome,
            Product(detection.FinalProductId, catalogue, language));
    }

    private static ProductDto? Product(Guid? id, CatalogueData catalogue, Language language) =>
        id is { } productId && catalogue.Products.TryGetValue(productId, out var product)
            ? new ProductDto(product.Id, product.NameIn(language), product.Category, product.IsPantryStaple, null)
            : null;

    // The Domain enums mirror the Vision enums value for value (see Domain.Fridge); mapped by name for safety.
    private static DetectionConfidence ToDomain(Vision.DetectionConfidence value) => value switch
    {
        Vision.DetectionConfidence.High => DetectionConfidence.High,
        Vision.DetectionConfidence.Medium => DetectionConfidence.Medium,
        _ => DetectionConfidence.Low,
    };

    private static DetectionEvidence ToDomain(Vision.VisionEvidence value) => value switch
    {
        Vision.VisionEvidence.ItemVisible => DetectionEvidence.ItemVisible,
        Vision.VisionEvidence.LabelReadable => DetectionEvidence.LabelReadable,
        Vision.VisionEvidence.PartlyHidden => DetectionEvidence.PartlyHidden,
        _ => DetectionEvidence.PackagingOnly,
    };

    private static DetectionCategory ToDomain(Vision.VisionCategory value) => value switch
    {
        Vision.VisionCategory.DairyAndEggs => DetectionCategory.DairyAndEggs,
        Vision.VisionCategory.Vegetables => DetectionCategory.Vegetables,
        Vision.VisionCategory.Fruit => DetectionCategory.Fruit,
        Vision.VisionCategory.MeatAndFish => DetectionCategory.MeatAndFish,
        Vision.VisionCategory.Pantry => DetectionCategory.Pantry,
        Vision.VisionCategory.Drinks => DetectionCategory.Drinks,
        _ => DetectionCategory.Other,
    };

    /// <summary>The Domain image quality of a vision answer.</summary>
    public static ScanImageQuality ToDomain(Vision.ScanImageQuality value) => value switch
    {
        Vision.ScanImageQuality.Ok => ScanImageQuality.None,
        Vision.ScanImageQuality.Blurry => ScanImageQuality.Blurry,
        Vision.ScanImageQuality.TooDark => ScanImageQuality.TooDark,
        Vision.ScanImageQuality.NotFood => ScanImageQuality.NoFoodVisible,
        _ => ScanImageQuality.PartlyVisible,
    };
}
