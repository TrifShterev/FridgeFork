using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>The search-term choice and the pack estimate of the Smart Shopping Basket (plan §6). Pure.</summary>
public sealed class SearchTermAndPackTests
{
    private static IndexedProduct Product(params CatalogueProductNameRow[] names)
    {
        var index = new TestCatalogue().Product("milk", ProductCategory.DairyAndEggs, false, ProductStatus.Active, names).Index();
        return index.Current.Products[TestCatalogue.P("milk")];
    }

    private static CatalogueProductNameRow N(Language lang, string name, TranslationStatus status = TranslationStatus.Reviewed) =>
        TestCatalogue.Name(lang, name, status);

    private static CatalogueProductNameRow[] Full() =>
        [N(Language.Bg, "мляко", TranslationStatus.Source), N(Language.En, "milk"), N(Language.Fi, "maito")];

    // ---------------------------------------------------------------- ShopSearchTerms

    [Fact]
    public void ReviewedTerm_Wins_AndIsFlaggedReviewed()
    {
        var term = ShopSearchTerms.For(Product(Full()), new ReviewedShopHints("  täysmaito 1 l ", null), Language.Fi);

        term.ShouldBe(new ShopSearchTerm("täysmaito 1 l", true));
    }

    [Fact]
    public void NoHint_UsesTheNameInTheRetailerLanguage_NotReviewed()
    {
        ShopSearchTerms.For(Product(Full()), null, Language.Fi).ShouldBe(new ShopSearchTerm("maito", false));
        ShopSearchTerms.For(Product(Full()), null, Language.Bg).ShouldBe(new ShopSearchTerm("мляко", false));
        ShopSearchTerms.For(Product(Full()), null, Language.En).ShouldBe(new ShopSearchTerm("milk", false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankTerm_FallsBackToTheName(string? blank) =>
        ShopSearchTerms.For(Product(Full()), new ReviewedShopHints(blank, Quantity.Of(1, Unit.Litre)), Language.Fi)
            .ShouldBe(new ShopSearchTerm("maito", false));

    [Fact]
    public void MissingLanguage_FallsBackToEnglish() =>
        ShopSearchTerms.For(Product(N(Language.Bg, "мляко", TranslationStatus.Source), N(Language.En, "milk")), null, Language.Fi)
            .ShouldBe(new ShopSearchTerm("milk", false));

    [Fact]
    public void AnUnreviewedTranslationIsNotShown_SoItFallsBackToEnglish() =>
        ShopSearchTerms.For(
                Product(N(Language.Bg, "мляко", TranslationStatus.Source), N(Language.En, "milk"), N(Language.Fi, "maito?", TranslationStatus.Draft)),
                null,
                Language.Fi)
            .ShouldBe(new ShopSearchTerm("milk", false));

    [Fact]
    public void OnlyTheSourceName_IsTheLastResort() =>
        ShopSearchTerms.For(Product(N(Language.Bg, "  мляко ", TranslationStatus.Source)), null, Language.Fi)
            .ShouldBe(new ShopSearchTerm("мляко", false));

    [Fact]
    public void TheRetailerLanguageDecides_NotTheOtherLanguages() =>
        ShopSearchTerms.For(Product(Full()), new ReviewedShopHints(null, null), Language.En).Term.ShouldBe("milk");

    // ---------------------------------------------------------------- PackEstimator

    private static PackEstimate? Estimate(Quantity? toBuy, Quantity? pack) => PackEstimator.Estimate(toBuy, pack);

    [Fact]
    public void FiveHundredGrams_InFourHundredGramPacks_NeedsTwo()
    {
        var estimate = Estimate(Quantity.Of(500, Unit.Gram), Quantity.Of(400, Unit.Gram)).ShouldNotBeNull();

        estimate.Packs.ShouldBe(2);
        estimate.Pack.ShouldBe(Quantity.Of(400, Unit.Gram));
        estimate.Buys.ShouldBe(Quantity.Of(800, Unit.Gram));
    }

    [Fact]
    public void AnExactMultiple_NeedsNoExtraPack() =>
        Estimate(Quantity.Of(800, Unit.Gram), Quantity.Of(400, Unit.Gram))!.Packs.ShouldBe(2);

    [Fact]
    public void LessThanOnePack_NeedsOne() =>
        Estimate(Quantity.Of(50, Unit.Gram), Quantity.Of(400, Unit.Gram))!.Packs.ShouldBe(1);

    [Fact]
    public void KilogramsAndGrams_AreCompared()
    {
        var kgNeed = Estimate(Quantity.Of(1.2m, Unit.Kilogram), Quantity.Of(500, Unit.Gram)).ShouldNotBeNull();
        var kgPack = Estimate(Quantity.Of(300, Unit.Gram), Quantity.Of(1, Unit.Kilogram)).ShouldNotBeNull();

        kgNeed.Packs.ShouldBe(3);
        kgNeed.Buys.ShouldBe(Quantity.Of(1.5m, Unit.Kilogram));
        kgPack.Packs.ShouldBe(1);
        kgPack.Buys.ShouldBe(Quantity.Of(1, Unit.Kilogram));
    }

    [Fact]
    public void MillilitresAndLitres_AreCompared()
    {
        var estimate = Estimate(Quantity.Of(1.5m, Unit.Litre), Quantity.Of(500, Unit.Millilitre)).ShouldNotBeNull();

        estimate.Packs.ShouldBe(3);
        estimate.Buys.ShouldBe(Quantity.Of(1.5m, Unit.Litre));
    }

    [Fact]
    public void ARangeNeed_UsesItsUpperBound() =>
        Estimate(Quantity.Range(300, 500, Unit.Gram), Quantity.Of(400, Unit.Gram))!.Packs.ShouldBe(2);

    [Fact]
    public void Pieces_AreNeverConvertedFromGrams()
    {
        Estimate(Quantity.Of(3, Unit.Piece), Quantity.Of(400, Unit.Gram)).ShouldBeNull();
        Estimate(Quantity.Of(300, Unit.Gram), Quantity.Of(6, Unit.Piece)).ShouldBeNull();
        Estimate(Quantity.Of(3, Unit.Piece), Quantity.Of(6, Unit.Piece))!.Packs.ShouldBe(1);
    }

    [Fact]
    public void GramsAndMillilitres_AreNotComparable() =>
        Estimate(Quantity.Of(300, Unit.Gram), Quantity.Of(300, Unit.Millilitre)).ShouldBeNull();

    [Fact]
    public void NoPackOrNoNeed_IsNull()
    {
        Estimate(Quantity.Of(300, Unit.Gram), null).ShouldBeNull();
        Estimate(null, Quantity.Of(300, Unit.Gram)).ShouldBeNull();
        Estimate(Quantity.ToTaste, Quantity.Of(300, Unit.Gram)).ShouldBeNull();
        Estimate(Quantity.Unspecified, Quantity.Of(300, Unit.Gram)).ShouldBeNull();
    }

    [Fact]
    public void AZeroPackOrZeroNeed_IsNull()
    {
        Estimate(Quantity.Of(300, Unit.Gram), Quantity.Of(0, Unit.Gram)).ShouldBeNull();
        Estimate(Quantity.Of(0, Unit.Gram), Quantity.Of(300, Unit.Gram)).ShouldBeNull();
    }

    [Fact]
    public void ARangePack_IsNull() => Estimate(Quantity.Of(300, Unit.Gram), Quantity.Range(200, 400, Unit.Gram)).ShouldBeNull();

    [Fact]
    public void MoreThanNineHundredNinetyNinePacks_IsNull()
    {
        PackEstimator.MaxPacks.ShouldBe(999);
        Estimate(Quantity.Of(999, Unit.Gram), Quantity.Of(1, Unit.Gram))!.Packs.ShouldBe(999);
        Estimate(Quantity.Of(1000, Unit.Gram), Quantity.Of(1, Unit.Gram)).ShouldBeNull();
        Estimate(Quantity.Of(1000, Unit.Kilogram), Quantity.Of(1, Unit.Gram)).ShouldBeNull();
    }
}
