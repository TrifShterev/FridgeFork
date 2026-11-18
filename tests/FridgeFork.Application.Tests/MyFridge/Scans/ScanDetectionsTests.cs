using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Products.Matching;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using VisionCategory = FridgeFork.Application.Vision.VisionCategory;
using VisionConfidence = FridgeFork.Application.Vision.DetectionConfidence;
using VisionEvidence = FridgeFork.Application.Vision.VisionEvidence;
using VisionItem = FridgeFork.Application.Vision.VisionItem;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>
/// The pure SnapMyFridge detection rules (plan section 11): the review state, the merge of items that resolve to one product,
/// the count and the one-tap quantity suggestion. No I/O. Vision types (what the model said) are aliased to <c>Vision*</c>;
/// the unaliased <c>DetectionConfidence</c> and friends are the stored Domain values.
/// </summary>
public sealed class ScanDetectionsTests
{
    private static CatalogueIndex Kitchen() => new TestCatalogue()
        .Product("milk", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Мляко", "Milk", "Maito"))
        .Product("egg", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Яйце", "Egg", "Kananmuna"))
        .Product("tomato", ProductCategory.Vegetables, names: TestCatalogue.AllNames("Домат", "Tomato", "Tomaatti"))
        .Product("bell", ProductCategory.Vegetables, names: TestCatalogue.AllNames("Чушка", "Bell pepper", "Paprika"))
        .Product("black", ProductCategory.Pantry, names: TestCatalogue.AllNames("Черен пипер", "Black pepper", "Mustapippuri"))
        .Index();

    private static IProductNameResolver Resolver() => new ProductNameResolver(Kitchen());

    private static VisionItem Item(
        string name,
        VisionConfidence confidence = VisionConfidence.High,
        VisionEvidence evidence = VisionEvidence.ItemVisible,
        int count = 0,
        VisionCategory category = VisionCategory.DairyAndEggs) =>
        new(name, category, confidence, evidence, count);

    private static IReadOnlyList<NewScanDetection> Build(params VisionItem[] items) =>
        ScanDetections.Build(items, Resolver(), Guid.NewGuid);

    private static Guid P(string key) => TestCatalogue.P(key);

    // ---------------------------------------------------------------- review state

    [Theory]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Exact, DetectionEvidence.ItemVisible, DetectionReview.Ready)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Synonym, DetectionEvidence.LabelReadable, DetectionReview.Ready)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Exact, DetectionEvidence.PartlyHidden, DetectionReview.Ready)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Exact, DetectionEvidence.PackagingOnly, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Synonym, DetectionEvidence.PackagingOnly, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Generalised, DetectionEvidence.ItemVisible, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.Fuzzy, DetectionEvidence.ItemVisible, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.Medium, DetectionMatchKind.Exact, DetectionEvidence.ItemVisible, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.Low, DetectionMatchKind.Exact, DetectionEvidence.ItemVisible, DetectionReview.NeedsReview)]
    [InlineData(DetectionConfidence.High, DetectionMatchKind.None, DetectionEvidence.ItemVisible, DetectionReview.Unmatched)]
    [InlineData(DetectionConfidence.Low, DetectionMatchKind.None, DetectionEvidence.PackagingOnly, DetectionReview.Unmatched)]
    public void ReviewOf_IsReadyOnlyForHighExactOrSynonymNotPackagingOnly(
        DetectionConfidence confidence,
        DetectionMatchKind kind,
        DetectionEvidence evidence,
        DetectionReview expected) =>
        ScanDetections.ReviewOf(confidence, kind, evidence).ShouldBe(expected);

    // ---------------------------------------------------------------- the one-tap quantity

    [Theory]
    [InlineData(DetectionConfidence.High, 1, true, 1)]
    [InlineData(DetectionConfidence.High, 12, true, 12)]
    [InlineData(DetectionConfidence.High, 13, true, null)]
    [InlineData(DetectionConfidence.High, 0, true, null)]
    [InlineData(DetectionConfidence.Medium, 3, true, null)]
    [InlineData(DetectionConfidence.Low, 3, true, null)]
    [InlineData(DetectionConfidence.High, 3, false, null)]
    public void SuggestedCount_IsOfferedOnlyForAHighConfidenceMatchedCountOfOneToTwelve(
        DetectionConfidence confidence,
        int count,
        bool matched,
        int? expected)
    {
        var productId = matched ? P("egg") : (Guid?)null;

        ScanDetections.SuggestedCount(confidence, count, productId).ShouldBe(expected);
    }

    // ---------------------------------------------------------------- merge by product

    [Fact]
    public void Build_ItemsResolvingToOneProduct_MergeIntoOneDetection_TheBestConfidenceWins()
    {
        var detections = Build(
            Item("whole milk", VisionConfidence.Medium, count: 3),
            Item("milk", VisionConfidence.High, count: 2));

        detections.Count.ShouldBe(1);
        var milk = detections[0];
        milk.ProductId.ShouldBe(P("milk"));
        milk.Label.ShouldBe("milk");
        milk.Confidence.ShouldBe(DetectionConfidence.High);
        milk.MatchKind.ShouldBe(DetectionMatchKind.Exact);
        milk.Review.ShouldBe(DetectionReview.Ready);
    }

    [Fact]
    public void Build_CountsAddUp_WhenEveryMergedItemIsCountable()
    {
        var detections = Build(
            Item("egg", count: 2),
            Item("eggs", count: 3));

        detections.Single().VisibleCount.ShouldBe(5);
    }

    [Fact]
    public void Build_CountsAreCappedAtTwenty()
    {
        var detections = Build(
            Item("egg", count: 15),
            Item("eggs", count: 10));

        detections.Single().VisibleCount.ShouldBe(ScanDetections.MaxVisibleCount);
        ScanDetections.MaxVisibleCount.ShouldBe(20);
    }

    [Fact]
    public void Build_CountsAreDropped_WhenOneMergedItemIsNotCountable()
    {
        var detections = Build(
            Item("egg", count: 3),
            Item("eggs", count: 0));

        detections.Single().VisibleCount.ShouldBe(0);
    }

    [Fact]
    public void Build_OnATie_InConfidence_TheBetterMatchKindWins()
    {
        // Both High: "milk" is an exact match, "whole milk" only a generalised one, so the exact item's label is kept.
        var detections = Build(
            Item("whole milk", VisionConfidence.High),
            Item("milk", VisionConfidence.High));

        detections.Single().Label.ShouldBe("milk");
        detections.Single().MatchKind.ShouldBe(DetectionMatchKind.Exact);
    }

    [Fact]
    public void Build_PositionsFollowTheFirstItemOfEachProduct()
    {
        // Egg, milk, egg again: the egg detection comes first (its first item was first), then milk.
        var detections = Build(
            Item("egg"),
            Item("milk"),
            Item("eggs"));

        detections.Select(d => d.Position).ShouldBe([0, 1]);
        detections[0].ProductId.ShouldBe(P("egg"));
        detections[1].ProductId.ShouldBe(P("milk"));
    }

    [Fact]
    public void Build_UnmatchedItems_MergeByTheirFoldedLabel()
    {
        var detections = Build(
            Item("cheddar cheese", VisionConfidence.Low, VisionEvidence.PackagingOnly),
            Item("Cheddar  Cheese!", VisionConfidence.Low, VisionEvidence.PackagingOnly));

        detections.Count.ShouldBe(1);
        detections[0].ProductId.ShouldBeNull();
        detections[0].MatchKind.ShouldBe(DetectionMatchKind.None);
        detections[0].Review.ShouldBe(DetectionReview.Unmatched);
    }

    [Fact]
    public void Build_AlternativesAreTheUnionWithoutTheChosenProduct_AtMostThree()
    {
        // "pepper" offers bell (chosen, by the Vegetables hint) and black as an alternative.
        var detections = Build(Item("pepper", category: VisionCategory.Vegetables));

        var pepper = detections.Single();
        pepper.ProductId.ShouldBe(P("bell"));
        pepper.AlternativeProductIds.ShouldContain(P("black"));
        pepper.AlternativeProductIds.ShouldNotContain(P("bell"));
        pepper.AlternativeProductIds.Count.ShouldBeLessThanOrEqualTo(ProductNameResolver.MaxAlternatives);
        pepper.Review.ShouldBe(DetectionReview.NeedsReview);
    }

    [Fact]
    public void Build_LongLabelsAreCutToSixtyCharacters()
    {
        var detections = Build(Item(new string('x', 80)));

        detections.Single().Label.Length.ShouldBe(ScanDetections.MaxLabelLength);
        ScanDetections.MaxLabelLength.ShouldBe(60);
    }

    [Fact]
    public void Build_AnItemWithNoMatchIsUnmatched_AndHasNoProduct()
    {
        var detections = Build(Item("dragon fruit sorbet", VisionConfidence.High, VisionEvidence.ItemVisible, count: 2));

        var only = detections.Single();
        only.ProductId.ShouldBeNull();
        only.Review.ShouldBe(DetectionReview.Unmatched);
        only.VisibleCount.ShouldBe(2);
        // No product, so no one-tap quantity suggestion either.
        ScanDetections.SuggestedCount(only.Confidence, only.VisibleCount, only.ProductId).ShouldBeNull();
    }

    [Fact]
    public void Build_KeepsTheModelsCategoryAndEvidence()
    {
        var detections = Build(Item("milk", VisionConfidence.High, VisionEvidence.LabelReadable, category: VisionCategory.DairyAndEggs));

        detections.Single().Category.ShouldBe(DetectionCategory.DairyAndEggs);
        detections.Single().Evidence.ShouldBe(DetectionEvidence.LabelReadable);
    }
}
