using FridgeFork.Application.Recipes.SearchCatalogue;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>
/// The photo tiebreak of <see cref="SearchCatalogueHandler"/>: inside the title group and inside the ingredient-only
/// group a recipe with a photo comes first, then the folded title; the photo never lifts an ingredient-only match above
/// a title match. Without <c>q</c> the photo comes first, then the title. Pro callers, English, no database.
/// </summary>
public sealed class SearchCatalogueTests
{
    private static IReadOnlyList<string> Search(TestCatalogue catalogue, string? q)
    {
        var handler = new SearchCatalogueHandler(catalogue.Index(), TestCaller.At(RoleLevel.Pro));
        var response = handler.Handle(new CatalogueSearchRequest(q, null, null, null, null, null, null), Language.En);
        return [.. response.Items.Select(i => i.Slug)];
    }

    [Fact]
    public void TitleMatches_PhotoFirst_ThenTitle()
    {
        // Titles are "<key> en". Both are title matches for "soup"; the one with a photo comes first even though its
        // title sorts later.
        var catalogue = new TestCatalogue()
            .Recipe("soup-a-plain", Course.Main, "x", ["a"])
            .Recipe("soup-b-photo", Course.Main, "x", ["a"], imageKey: PhotoKey("soup-b-photo"));

        Search(catalogue, "soup").ShouldBe(["soup-b-photo", "soup-a-plain"]);
    }

    [Fact]
    public void IngredientOnlyMatch_WithAPhoto_NeverAboveATitleMatchWithoutOne()
    {
        var catalogue = new TestCatalogue()
            .Recipe("soup-plain", Course.Main, "x", ["a"])
            .Recipe("zz-photo", Course.Main, "x", ["soup"], imageKey: PhotoKey("zz-photo"));

        Search(catalogue, "soup").ShouldBe(["soup-plain", "zz-photo"]);
    }

    [Fact]
    public void IngredientOnlyGroup_PhotoFirst_ThenTitle_AfterTheTitleGroup()
    {
        var catalogue = new TestCatalogue()
            .Recipe("soup-a-plain", Course.Main, "x", ["a"])
            .Recipe("soup-b-photo", Course.Main, "x", ["a"], imageKey: PhotoKey("soup-b-photo"))
            .Recipe("zz-plain", Course.Main, "x", ["soup"])
            .Recipe("zz-photo", Course.Main, "x", ["soup"], imageKey: PhotoKey("zz-photo"));

        Search(catalogue, "soup").ShouldBe(["soup-b-photo", "soup-a-plain", "zz-photo", "zz-plain"]);
    }

    [Fact]
    public void NoQuery_PhotoFirst_ThenTitle()
    {
        var catalogue = new TestCatalogue()
            .Recipe("b-plain", Course.Main, "x", ["a"])
            .Recipe("a-plain", Course.Main, "x", ["a"])
            .Recipe("d-photo", Course.Main, "x", ["a"], imageKey: PhotoKey("d-photo"))
            .Recipe("c-photo", Course.Main, "x", ["a"], imageKey: PhotoKey("c-photo"));

        var slugs = Search(catalogue, null);

        slugs.ShouldBe(["c-photo", "d-photo", "a-plain", "b-plain"]);
    }

    [Fact]
    public void PhotoCards_CarryAnImageUrl()
    {
        var catalogue = new TestCatalogue()
            .Recipe("photo", Course.Main, "x", ["a"], imageKey: PhotoKey("photo"))
            .Recipe("plain", Course.Main, "x", ["a"]);
        var handler = new SearchCatalogueHandler(catalogue.Index(), TestCaller.At(RoleLevel.Pro));

        var items = handler.Handle(new CatalogueSearchRequest(null, null, null, null, null, null, null), Language.En).Items;

        items.Single(i => i.Slug == "photo").ImageUrl.ShouldBe(MediaKeys.PublicPath(PhotoKey("photo")));
        items.Single(i => i.Slug == "plain").ImageUrl.ShouldBeNull();
    }
}
