using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary><see cref="CatalogueIndex.ApplyProductNames"/>: an admin's name edit patches one product in memory.</summary>
public sealed class CatalogueIndexApplyProductNamesTests
{
    private static CatalogueIndex Loaded() =>
        new TestCatalogue()
            .Product("tomato", names: AllNames("домат", "tomato", "tomaatti"))
            .Product("onion", names: AllNames("лук", "onion", "sipuli"))
            .Recipe("soup", Course.Main, "x", ["tomato", "onion"])
            .Index();

    [Fact]
    public void ReplacesOnlyThatProductsNames_AndSearchFindsTheNewNameAtOnce()
    {
        var index = Loaded();
        var onionBefore = index.Current.Products[P("onion")];

        index.ApplyProductNames(P("tomato"), [Name(Language.Bg, "домат", TranslationStatus.Source), Name(Language.En, "tomato"), Name(Language.Fi, "kirsikkatomaatti", TranslationStatus.Reviewed, "tomaatti")]);

        var data = index.Current;
        data.Products[P("tomato")].Names[Language.Fi].Name.ShouldBe("kirsikkatomaatti");
        data.Products[P("tomato")].Names[Language.Fi].Synonyms.ShouldBe(["tomaatti"]);
        data.Products[P("tomato")].Names[Language.En].Name.ShouldBe("tomato");
        data.SearchIn(Language.Fi).Search("kirsikka", null, 5).ShouldHaveSingleItem().Product.Id.ShouldBe(P("tomato"));
        data.Products[P("onion")].Names.Values.Select(n => n.Name).ShouldBe(onionBefore.Names.Values.Select(n => n.Name));
        data.SearchIn(Language.Fi).Search("sipuli", null, 5).ShouldHaveSingleItem().Product.Id.ShouldBe(P("onion"));
    }

    [Fact]
    public void ARowForAMissingLanguage_MakesTheProductSearchableThere()
    {
        var index = new TestCatalogue()
            .Product("egg", names: [Name(Language.Bg, "яйце", TranslationStatus.Source), Name(Language.En, "egg")])
            .Recipe("omelette", Course.Main, "x", ["egg"])
            .Index();
        index.Current.Products[P("egg")].IsSearchable(Language.Fi).ShouldBeFalse();

        index.ApplyProductNames(P("egg"), [Name(Language.Bg, "яйце", TranslationStatus.Source), Name(Language.En, "egg"), Name(Language.Fi, "kananmuna")]);

        index.Current.Products[P("egg")].IsSearchable(Language.Fi).ShouldBeTrue();
        index.Current.SearchIn(Language.Fi).Search("kananm", null, 5).ShouldHaveSingleItem().Product.Id.ShouldBe(P("egg"));
    }

    [Fact]
    public void RecipesAndOtherProductFlags_StayAsTheyWere()
    {
        var index = new TestCatalogue()
            .Staple("salt")
            .Product("tomato")
            .Recipe("soup", Course.Main, "x", ["tomato", "salt"])
            .Index();
        var before = index.Current;

        index.ApplyProductNames(P("tomato"), [Name(Language.Bg, "домат", TranslationStatus.Source)]);

        var after = index.Current;
        after.RecipesById.Keys.ShouldBe(before.RecipesById.Keys, ignoreOrder: true);
        after.RecipesById[R("soup")].AllProducts.ShouldBe(before.RecipesById[R("soup")].AllProducts, ignoreOrder: true);
        after.Products[P("salt")].IsPantryStaple.ShouldBeTrue();
        after.Products[P("tomato")].Category.ShouldBe(before.Products[P("tomato")].Category);
        after.Products[P("tomato")].Status.ShouldBe(before.Products[P("tomato")].Status);
    }

    [Fact]
    public void BeforeTheFirstLoad_IsANoOp()
    {
        var index = new CatalogueIndex(TimeProvider.System);

        Should.NotThrow(() => index.ApplyProductNames(P("tomato"), [Name(Language.Bg, "домат", TranslationStatus.Source)]));

        index.IsReady.ShouldBeFalse();
    }

    [Fact]
    public void AnUnknownProduct_IsIgnored()
    {
        var index = Loaded();
        var before = index.Current;

        index.ApplyProductNames(P("ghost"), [Name(Language.Bg, "призрак", TranslationStatus.Source)]);

        index.Current.Products.ContainsKey(P("ghost")).ShouldBeFalse();
        index.Current.Products.Count.ShouldBe(before.Products.Count);
    }

    [Fact]
    public void NullNames_Throws() => Should.Throw<ArgumentNullException>(() => Loaded().ApplyProductNames(P("tomato"), null!));
}
