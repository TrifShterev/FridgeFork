using FridgeFork.Application.Common;
using FridgeFork.Application.Products.Matching;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Vision;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.Tests.Products.Matching;

/// <summary>
/// The label → catalogue resolver of SnapMyFridge (plan section 11), in memory over a small catalogue. Each step is tested
/// on its own: exact, singular or plural, synonym, generalised, one-edit or head-noun fuzzy, ties, and no match. Pending
/// products are never candidates.
/// </summary>
public sealed class ProductNameResolverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CatalogueIndex Kitchen() => new TestCatalogue()
        .Product("milk", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Мляко", "Milk", "Maito"))
        .Product("egg", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Яйце", "Egg", "Kananmuna"))
        .Product("tomato", ProductCategory.Vegetables, names: TestCatalogue.AllNames("Домат", "Tomato", "Tomaatti"))
        .Product(
            "courgette",
            ProductCategory.Vegetables,
            names:
            [
                TestCatalogue.Name(Language.Bg, "Тиквичка", TranslationStatus.Source),
                TestCatalogue.Name(Language.En, "Courgette", TranslationStatus.Reviewed, "zucchini"),
                TestCatalogue.Name(Language.Fi, "Kesäkurpitsa", TranslationStatus.Reviewed),
            ])
        .Product("bell", ProductCategory.Vegetables, names: TestCatalogue.AllNames("Чушка", "Bell pepper", "Paprika"))
        .Product("black", ProductCategory.Pantry, names: TestCatalogue.AllNames("Черен пипер", "Black pepper", "Mustapippuri"))
        .Product("yogurt", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Кисело мляко", "Yogurt", "Jogurtti"))
        .Product("cream-dairy", ProductCategory.DairyAndEggs, names: TestCatalogue.AllNames("Сметана", "Cream", "Kerma"))
        .Product("cream-pantry", ProductCategory.Pantry, names: TestCatalogue.AllNames("Крем", "Cream", "Kerma pakaste"))
        .Product("mystery", ProductCategory.Pantry, status: ProductStatus.PendingReview, names: TestCatalogue.AllNames("Мистерия", "Mystery", "Mysteeri"))
        .Product("lentil", ProductCategory.Pantry, names: [TestCatalogue.Name(Language.En, "Lentil", TranslationStatus.Draft)])
        .Index();

    private static ProductNameResolver Resolver(CatalogueIndex? index = null) => new(index ?? Kitchen());

    private static Guid P(string key) => TestCatalogue.P(key);

    // ---------------------------------------------------------------- the steps, in order

    [Theory]
    [InlineData("milk", "milk")]
    [InlineData("Milk", "milk")]
    [InlineData("  MILK  ", "milk")]
    public void Exact_TheFoldedLabelEqualsAnEnglishName(string label, string key)
    {
        var result = Resolver().Resolve(label, VisionCategory.DairyAndEggs);

        result.Kind.ShouldBe(DetectionMatchKind.Exact);
        result.Best!.Id.ShouldBe(P(key));
    }

    [Theory]
    [InlineData("eggs", "egg")]
    [InlineData("tomatoes", "tomato")]
    [InlineData("egg", "egg")]
    public void Exact_TheSingularOrThePluralOfAnEnglishNameMatches(string label, string key)
    {
        var result = Resolver().Resolve(label, VisionCategory.Vegetables);

        result.Kind.ShouldBe(DetectionMatchKind.Exact);
        result.Best!.Id.ShouldBe(P(key));
    }

    [Fact]
    public void Synonym_TheLabelEqualsAnEnglishSynonym()
    {
        var result = Resolver().Resolve("zucchini", VisionCategory.Vegetables);

        result.Kind.ShouldBe(DetectionMatchKind.Synonym);
        result.Best!.Id.ShouldBe(P("courgette"));
    }

    [Theory]
    [InlineData("cherry tomato", "tomato")]
    [InlineData("fresh whole milk", "milk")]
    public void Generalised_TheQualifiersAreDroppedUntilAProductMatches(string label, string key)
    {
        var result = Resolver().Resolve(label, VisionCategory.Vegetables);

        result.Kind.ShouldBe(DetectionMatchKind.Generalised);
        result.Best!.Id.ShouldBe(P(key));
    }

    [Fact]
    public void Fuzzy_OneEditAway_ForAFiveLetterOrLongerName_IsFuzzy()
    {
        // "yoghurt" is one deletion from "yogurt" (both 5+ letters).
        var result = Resolver().Resolve("yoghurt", VisionCategory.DairyAndEggs);

        result.Kind.ShouldBe(DetectionMatchKind.Fuzzy);
        result.Best!.Id.ShouldBe(P("yogurt"));
    }

    [Theory]
    [InlineData(VisionCategory.Vegetables, "bell")]
    [InlineData(VisionCategory.Pantry, "black")]
    public void Fuzzy_AHeadNoun_PointsToTheSpecificProductsEndingInIt_TheCategoryHintPicksOne(VisionCategory hint, string key)
    {
        // "pepper" is the head noun of "bell pepper" and "black pepper"; the hint breaks the tie, the other is offered.
        var other = key == "bell" ? "black" : "bell";

        var result = Resolver().Resolve("pepper", hint);

        result.Kind.ShouldBe(DetectionMatchKind.Fuzzy);
        result.Best!.Id.ShouldBe(P(key));
        result.Alternatives.Select(p => p.Id).ShouldContain(P(other));
    }

    [Fact]
    public void Fuzzy_AHeadNoun_OffersBothCandidates_WhenTheHintSaysNothing()
    {
        var result = Resolver().Resolve("pepper", VisionCategory.Other);

        result.Kind.ShouldBe(DetectionMatchKind.Fuzzy);
        var ids = new[] { result.Best!.Id }.Concat(result.Alternatives.Select(p => p.Id)).ToArray();
        ids.ShouldContain(P("bell"));
        ids.ShouldContain(P("black"));
    }

    // ---------------------------------------------------------------- ties

    [Fact]
    public void ATie_BrokenByTheCategoryHint_IsExact()
    {
        // Two products are called "Cream"; the model's category decides.
        var result = Resolver().Resolve("cream", VisionCategory.DairyAndEggs);

        result.Kind.ShouldBe(DetectionMatchKind.Exact);
        result.Best!.Id.ShouldBe(P("cream-dairy"));
    }

    [Fact]
    public void ATie_BrokenByTheOtherCategory_PicksThePantryCream()
    {
        var result = Resolver().Resolve("cream", VisionCategory.Pantry);

        result.Kind.ShouldBe(DetectionMatchKind.Exact);
        result.Best!.Id.ShouldBe(P("cream-pantry"));
    }

    [Fact]
    public void ATie_NotBrokenByTheHint_IsLeftFuzzy_WithTheTiedProductsAsCandidates()
    {
        var result = Resolver().Resolve("cream", VisionCategory.Other);

        result.Kind.ShouldBe(DetectionMatchKind.Fuzzy);
        var ids = new[] { result.Best!.Id }.Concat(result.Alternatives.Select(p => p.Id)).ToArray();
        ids.ShouldContain(P("cream-dairy"));
        ids.ShouldContain(P("cream-pantry"));
    }

    // ---------------------------------------------------------------- no match, and what is never a candidate

    [Theory]
    [InlineData("cheddar cheese")]
    [InlineData("")]
    [InlineData("   ")]
    public void Unmatched_NothingInTheCatalogueFits(string label)
    {
        var result = Resolver().Resolve(label, VisionCategory.DairyAndEggs);

        result.Kind.ShouldBe(DetectionMatchKind.None);
        result.Best.ShouldBeNull();
        result.Alternatives.ShouldBeEmpty();
    }

    [Fact]
    public void APendingReviewProduct_IsNeverMatched()
    {
        var result = Resolver().Resolve("mystery", VisionCategory.Pantry);

        result.Kind.ShouldBe(DetectionMatchKind.None);
        result.Best.ShouldBeNull();
    }

    [Fact]
    public void ADraftEnglishName_StillMatches_BecauseMatchingIsInternal()
    {
        // Only the shown names are displayed; the lookup uses every English name (see ProductNameResolver).
        var result = Resolver().Resolve("lentil", VisionCategory.Pantry);

        result.Kind.ShouldBe(DetectionMatchKind.Exact);
        result.Best!.Id.ShouldBe(P("lentil"));
    }

    [Fact]
    public void BeforeTheCatalogueLoads_TheResolverThrowsCatalogueNotReady()
    {
        var empty = new CatalogueIndex(TimeProvider.System);

        Should.Throw<CatalogueNotReadyException>(() => Resolver(empty).Resolve("milk", VisionCategory.DairyAndEggs));
    }

    [Fact]
    public void TheAnswerNeverNamesMoreThanThreeAlternatives()
    {
        var result = Resolver().Resolve("cream", VisionCategory.Other);

        result.Alternatives.Count.ShouldBeLessThanOrEqualTo(ProductNameResolver.MaxAlternatives);
        result.Alternatives.ShouldNotContain(p => p.Id == result.Best!.Id);
    }
}
