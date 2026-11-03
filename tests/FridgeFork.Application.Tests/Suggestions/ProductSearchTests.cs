using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>Product search over the in-memory index: folding, word prefixes, synonyms, ranking, filters.</summary>
public sealed class ProductSearchTests
{
    private static IReadOnlyList<ProductSearchHit> Search(
        TestCatalogue catalogue,
        Language language,
        string? query,
        ProductCategory? category = null,
        int limit = 20) =>
        catalogue.Index().Current.SearchIn(language).Search(query, category, limit);

    private static Guid[] Ids(IEnumerable<ProductSearchHit> hits) => [.. hits.Select(h => h.Product.Id)];

    // ---- folding

    [Theory]
    [InlineData("olj")]
    [InlineData("öljy")]
    [InlineData("ÖLJ")]
    [InlineData("Oljy")]
    public void Search_IsAccentInsensitive_FinnishUmlauts(string query)
    {
        var catalogue = new TestCatalogue().Product("oil", names: AllNames("олио", "oil", "öljy"));

        Ids(Search(catalogue, Language.Fi, query)).ShouldBe([P("oil")]);
    }

    [Theory]
    [InlineData("creme")]
    [InlineData("CRÈME")]
    [InlineData("crème fra")]
    public void Search_IsAccentInsensitive_InTheQueryAndInTheName(string query)
    {
        var catalogue = new TestCatalogue().Product("cf", names: AllNames("крем фреш", "Crème fraîche"));

        Ids(Search(catalogue, Language.En, query)).ShouldBe([P("cf")]);
    }

    [Theory]
    [InlineData("йог")]
    [InlineData("иог")]
    [InlineData("Йогурт")]
    [InlineData("ИОГУРТ")]
    public void Search_TreatsShortIAndIAsTheSameLetter_InBulgarian(string query)
    {
        var catalogue = new TestCatalogue().Product("yogurt", names: AllNames("йогурт", "yogurt", "jogurtti"));

        Ids(Search(catalogue, Language.Bg, query)).ShouldBe([P("yogurt")]);
    }

    [Theory]
    [InlineData("МЛЯКО")]
    [InlineData("Мля")]
    [InlineData("мляко")]
    public void Search_IsCaseInsensitive_ForCyrillicUpperCase(string query)
    {
        var catalogue = new TestCatalogue().Product("milk", names: AllNames("мляко", "milk", "maito"));

        Ids(Search(catalogue, Language.Bg, query)).ShouldBe([P("milk")]);
    }

    [Fact]
    public void Search_FindsAnUpperCaseNameWithALowerCaseQuery()
    {
        var catalogue = new TestCatalogue().Product("cheese", names: AllNames("СИРЕНЕ", "CHEESE"));

        Ids(Search(catalogue, Language.Bg, "сир")).ShouldBe([P("cheese")]);
        Ids(Search(catalogue, Language.En, "chee")).ShouldBe([P("cheese")]);
    }

    [Fact]
    public void Search_PunctuationInTheNameActsAsAWordBoundary()
    {
        var catalogue = new TestCatalogue().Product("tomato", names: AllNames("сушени домати", "sun-dried tomatoes"));

        Ids(Search(catalogue, Language.En, "dried")).ShouldBe([P("tomato")]);
        Ids(Search(catalogue, Language.En, "sun dried")).ShouldBe([P("tomato")]);
        Ids(Search(catalogue, Language.En, "tomato")).ShouldBe([P("tomato")]);
    }

    // ---- prefixes

    [Fact]
    public void Search_MatchesTheStartOfAnyWord_NotTheMiddleOfOne()
    {
        var catalogue = new TestCatalogue().Product("wc", ProductCategory.DairyAndEggs, names: AllNames("сирене", "white cheese"));

        Ids(Search(catalogue, Language.En, "chee")).ShouldBe([P("wc")]);
        Ids(Search(catalogue, Language.En, "whi")).ShouldBe([P("wc")]);
        Ids(Search(catalogue, Language.En, "white c")).ShouldBe([P("wc")]);
        Search(catalogue, Language.En, "hite").ShouldBeEmpty();
        Search(catalogue, Language.En, "eese").ShouldBeEmpty();
        Search(catalogue, Language.En, "cheese white").ShouldBeEmpty();
    }

    [Fact]
    public void Search_NoMatch_ReturnsNothing()
    {
        var catalogue = new TestCatalogue().Product("milk");

        Search(catalogue, Language.En, "zzz").ShouldBeEmpty();
    }

    [Fact]
    public void Search_IsPerLanguage_ANameInAnotherLanguageIsNotFound()
    {
        var catalogue = new TestCatalogue().Product("cheese", names: AllNames("сирене", "cheese", "juusto"));

        Search(catalogue, Language.Bg, "cheese").ShouldBeEmpty();
        Search(catalogue, Language.En, "сирене").ShouldBeEmpty();
        Ids(Search(catalogue, Language.Fi, "juu")).ShouldBe([P("cheese")]);
    }

    [Fact]
    public void Search_ReturnsTheNameInTheSearchLanguage()
    {
        var catalogue = new TestCatalogue().Product("cheese", names: AllNames("сирене", "cheese", "juusto"));

        var hit = Search(catalogue, Language.Fi, "j").ShouldHaveSingleItem();

        hit.Name.ShouldBe("juusto");
        hit.MatchedSynonym.ShouldBeNull();
    }

    // ---- synonyms

    [Fact]
    public void Search_MatchesSynonyms_AndReportsTheMatchedSynonym()
    {
        var catalogue = new TestCatalogue().Product(
            "tomato",
            names:
            [
                Name(Language.Bg, "домат", TranslationStatus.Source, "помидор", "томат"),
                Name(Language.En, "tomato"),
                Name(Language.Fi, "tomaatti"),
            ]);

        var hit = Search(catalogue, Language.Bg, "помид").ShouldHaveSingleItem();

        hit.Product.Id.ShouldBe(P("tomato"));
        hit.Name.ShouldBe("домат");
        hit.MatchedSynonym.ShouldBe("помидор");
    }

    [Fact]
    public void Search_SynonymMatchIsAlsoAccentAndCaseInsensitive()
    {
        var catalogue = new TestCatalogue().Product(
            "oil",
            names:
            [
                Name(Language.Bg, "олио", TranslationStatus.Source),
                Name(Language.En, "oil"),
                Name(Language.Fi, "öljy", TranslationStatus.Reviewed, "Ruokaöljy"),
            ]);

        var hit = Search(catalogue, Language.Fi, "RUOKAOLJ").ShouldHaveSingleItem();

        hit.MatchedSynonym.ShouldBe("Ruokaöljy");
    }

    [Fact]
    public void Search_AProductMatchingByNameAndBySynonym_IsReturnedOnceAsANameMatch()
    {
        var catalogue = new TestCatalogue().Product(
            "ham",
            names:
            [
                Name(Language.Bg, "шунка", TranslationStatus.Source),
                Name(Language.En, "ham", TranslationStatus.Reviewed, "hamon"),
                Name(Language.Fi, "kinkku"),
            ]);

        var hit = Search(catalogue, Language.En, "ham").ShouldHaveSingleItem();

        hit.MatchedSynonym.ShouldBeNull();
    }

    // ---- ranking

    [Fact]
    public void Search_Ranking_ExactName_ThenNamePrefix_ThenSynonymPrefix_ThenWordInName_ThenWordInSynonym()
    {
        var catalogue = new TestCatalogue()
            .Product("gammon", names: [Name(Language.Bg, "гамон", TranslationStatus.Source), Name(Language.En, "gammon", TranslationStatus.Reviewed, "boiled ham")])
            .Product("smoked-ham", names: AllNames("пушена шунка", "smoked ham"))
            .Product("pork", names: [Name(Language.Bg, "свинско", TranslationStatus.Source), Name(Language.En, "pork", TranslationStatus.Reviewed, "hammy")])
            .Product("hamburger", names: AllNames("хамбургер", "hamburger"))
            .Product("ham", names: AllNames("шунка", "ham"));

        var hits = Search(catalogue, Language.En, "ham");

        Ids(hits).ShouldBe([P("ham"), P("hamburger"), P("pork"), P("smoked-ham"), P("gammon")]);
        hits.Single(h => h.Product.Id == P("pork")).MatchedSynonym.ShouldBe("hammy");
        hits.Single(h => h.Product.Id == P("gammon")).MatchedSynonym.ShouldBe("boiled ham");
        hits.Single(h => h.Product.Id == P("smoked-ham")).MatchedSynonym.ShouldBeNull();
    }

    [Fact]
    public void Search_WithinTheSameRank_MoreUsedProductsComeFirst()
    {
        var catalogue = new TestCatalogue()
            .Product("carp", ProductCategory.MeatAndFish)
            .Product("caraway", ProductCategory.Pantry)
            .Product("carrot", ProductCategory.Vegetables)
            .Recipe("r1", Course.Main, "x", ["carrot"])
            .Recipe("r2", Course.Main, "x", ["carrot", "caraway"]);

        Ids(Search(catalogue, Language.En, "car")).ShouldBe([P("carrot"), P("caraway"), P("carp")]);
    }

    [Fact]
    public void Search_WithinTheSameRankAndUsage_ShorterNamesComeFirst_ThenAlphabetical()
    {
        var catalogue = new TestCatalogue()
            .Products("cabbage", "cab", "oat", "oak");

        Ids(Search(catalogue, Language.En, "ca")).ShouldBe([P("cab"), P("cabbage")]);
        Ids(Search(catalogue, Language.En, "oa")).ShouldBe([P("oak"), P("oat")]);
    }

    [Fact]
    public void Search_Limit_CutsTheResults_AndZeroOrLessReturnsNothing()
    {
        var catalogue = new TestCatalogue().Products("ab1", "ab2", "ab3", "ab4");

        Search(catalogue, Language.En, "ab", limit: 2).Count.ShouldBe(2);
        Search(catalogue, Language.En, "ab", limit: 50).Count.ShouldBe(4);
        Search(catalogue, Language.En, "ab", limit: 0).ShouldBeEmpty();
        Search(catalogue, Language.En, null, limit: -1).ShouldBeEmpty();
    }

    // ---- category

    [Fact]
    public void Search_CategoryFilter_KeepsOnlyThatCategory()
    {
        var catalogue = new TestCatalogue()
            .Product("tomato", ProductCategory.Vegetables)
            .Product("tofu", ProductCategory.Pantry)
            .Product("tongue", ProductCategory.MeatAndFish);

        Ids(Search(catalogue, Language.En, "to", ProductCategory.Pantry)).ShouldBe([P("tofu")]);
        Ids(Search(catalogue, Language.En, "to", ProductCategory.Vegetables)).ShouldBe([P("tomato")]);
        Search(catalogue, Language.En, "to", ProductCategory.DairyAndEggs).ShouldBeEmpty();
        Search(catalogue, Language.En, "to").Count.ShouldBe(3);
    }

    [Fact]
    public void Search_CategoryFilter_AlsoAppliesToSynonymAndWordMatches()
    {
        var catalogue = new TestCatalogue()
            .Product("a", ProductCategory.Vegetables, names: AllNames("red pepper"))
            .Product("b", ProductCategory.Pantry, names: AllNames("black pepper"));

        Ids(Search(catalogue, Language.En, "pepp", ProductCategory.Pantry)).ShouldBe([P("b")]);
    }

    // ---- empty search

    [Fact]
    public void EmptySearch_ListsProductsByHowManyListedRecipesUseThem()
    {
        var catalogue = new TestCatalogue()
            .Products("p5", "p4")
            .Recipe("r1", Course.Main, "x", ["p1", "p2", "p3"])
            .Recipe("r2", Course.Main, "x", ["p1", "p2"])
            .Recipe("r3", Course.Main, "x", ["p1"]);

        // p1 3 uses, p2 2, p3 1, then p4 and p5 (unused) alphabetically
        Ids(Search(catalogue, Language.En, null)).ShouldBe([P("p1"), P("p2"), P("p3"), P("p4"), P("p5")]);
        Ids(Search(catalogue, Language.En, string.Empty)).ShouldBe([P("p1"), P("p2"), P("p3"), P("p4"), P("p5")]);
        Ids(Search(catalogue, Language.En, "   ")).ShouldBe([P("p1"), P("p2"), P("p3"), P("p4"), P("p5")]);
    }

    [Fact]
    public void EmptySearch_RespectsTheLimitAndTheCategory()
    {
        var catalogue = new TestCatalogue()
            .Product("veg1", ProductCategory.Vegetables)
            .Product("veg2", ProductCategory.Vegetables)
            .Product("meat", ProductCategory.MeatAndFish)
            .Recipe("r1", Course.Main, "x", ["veg2", "meat"]);

        Ids(Search(catalogue, Language.En, null, limit: 2)).ShouldBe([P("meat"), P("veg2")]);
        Ids(Search(catalogue, Language.En, null, ProductCategory.Vegetables)).ShouldBe([P("veg2"), P("veg1")]);
    }

    [Fact]
    public void EmptySearch_ReturnsNoSynonymMatch()
    {
        var catalogue = new TestCatalogue().Product("x", names: [Name(Language.Bg, "х", TranslationStatus.Source, "syn"), Name(Language.En, "x", TranslationStatus.Reviewed, "syn")]);

        Search(catalogue, Language.En, null).ShouldHaveSingleItem().MatchedSynonym.ShouldBeNull();
    }

    // ---- what is searchable

    [Fact]
    public void DraftProductNames_AreNotSearchable_InThatLanguage()
    {
        var catalogue = new TestCatalogue().Product(
            "cheese",
            names:
            [
                Name(Language.Bg, "сирене", TranslationStatus.Source),
                Name(Language.En, "cheese", TranslationStatus.Draft, "curd"),
                Name(Language.Fi, "juusto"),
            ]);

        Search(catalogue, Language.En, "chee").ShouldBeEmpty();
        Search(catalogue, Language.En, "curd").ShouldBeEmpty();
        Search(catalogue, Language.En, null).ShouldBeEmpty();
        Ids(Search(catalogue, Language.Bg, "сир")).ShouldBe([P("cheese")]);
        Ids(Search(catalogue, Language.Fi, "juu")).ShouldBe([P("cheese")]);
    }

    [Fact]
    public void MachineProductNames_AreNotSearchable_BecauseCatalogueProductsAreReviewedOnly()
    {
        var catalogue = new TestCatalogue().Product(
            "cheese",
            names:
            [
                Name(Language.Bg, "сирене", TranslationStatus.Source),
                Name(Language.En, "cheese", TranslationStatus.Machine),
            ]);

        Search(catalogue, Language.En, "chee").ShouldBeEmpty();
    }

    [Fact]
    public void ProductsPendingReview_AreNotSearchable_InAnyLanguage()
    {
        var catalogue = new TestCatalogue().Product("new", status: ProductStatus.PendingReview, names: AllNames("ново", "new thing", "uusi"));

        Search(catalogue, Language.Bg, "нов").ShouldBeEmpty();
        Search(catalogue, Language.En, "new").ShouldBeEmpty();
        Search(catalogue, Language.Fi, null).ShouldBeEmpty();
    }

    [Fact]
    public void ProductsPendingReview_AreKnownToTheIndexForMatching_ButNotSearchable()
    {
        var catalogue = new TestCatalogue()
            .Product("new", status: ProductStatus.PendingReview)
            .Recipe("r", Course.Main, "x", ["new"]);

        var data = catalogue.Index().Current;

        data.Products[P("new")].Status.ShouldBe(ProductStatus.PendingReview);
        data.Products[P("new")].IsSearchable(Language.En).ShouldBeFalse();
    }

    [Fact]
    public void BlankNames_AreIgnored()
    {
        var catalogue = new TestCatalogue().Product("x", names: [Name(Language.En, "   "), Name(Language.Bg, "х", TranslationStatus.Source)]);

        Search(catalogue, Language.En, null).ShouldBeEmpty();
        Ids(Search(catalogue, Language.Bg, "х")).ShouldBe([P("x")]);
    }

    // ---- folding helper

    [Theory]
    [InlineData("Öljy", "oljy")]
    [InlineData("ЙОГУРТ", "иогурт")]
    [InlineData("  White   Cheese ", "white cheese")]
    [InlineData("sun-dried (tomatoes)", "sun dried tomatoes")]
    [InlineData("Crème fraîche", "creme fraiche")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("!!!", "")]
    public void TextFolding_Fold_LowerCasesRemovesAccentsAndCollapsesSeparators(string input, string expected) =>
        TextFolding.Fold(input).ShouldBe(expected);

    [Fact]
    public void TextFolding_Fold_Null_IsEmpty() =>
        TextFolding.Fold(null).ShouldBeEmpty();
}
