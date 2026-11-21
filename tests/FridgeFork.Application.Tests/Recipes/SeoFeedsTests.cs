using FridgeFork.Application.Recipes;
using FridgeFork.Application.Recipes.Seo;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>The indexing rule, the sitemap feed, browse hubs, facets and related recipes (pure, in memory).</summary>
public sealed class SeoFeedsTests
{
    // ---- RecipeIndexing

    [Theory]
    [InlineData(ContentSource.Gotvach, false)]
    [InlineData(ContentSource.Kaggle, true)]
    [InlineData(ContentSource.Web, true)]
    [InlineData(ContentSource.User, true)]
    [InlineData(ContentSource.Admin, true)]
    public void IsIndexable_ListedRecipe_OnlyGotvachIsFalse(ContentSource source, bool expected) =>
        Assert.Equal(expected, RecipeIndexing.IsIndexable(isListed: true, source));

    [Theory]
    [InlineData(ContentSource.Gotvach)]
    [InlineData(ContentSource.Kaggle)]
    [InlineData(ContentSource.Admin)]
    public void IsIndexable_UnlistedRecipe_IsFalse(ContentSource source) =>
        Assert.False(RecipeIndexing.IsIndexable(isListed: false, source));

    [Fact]
    public void IsIndexable_UndefinedEnumValue_IsFalse() =>
        Assert.False(RecipeIndexing.IsIndexable(isListed: true, (ContentSource)999));

    [Fact]
    public void IsIndexable_OriginOverload_AppliesListingRule()
    {
        IReadOnlyDictionary<Language, TranslationStatus> all = new Dictionary<Language, TranslationStatus>
        {
            [Language.Bg] = TranslationStatus.Source,
            [Language.En] = TranslationStatus.Reviewed,
            [Language.Fi] = TranslationStatus.Reviewed,
        };
        IReadOnlyDictionary<Language, TranslationStatus> draft = new Dictionary<Language, TranslationStatus>
        {
            [Language.Bg] = TranslationStatus.Source,
            [Language.En] = TranslationStatus.Draft,
            [Language.Fi] = TranslationStatus.Reviewed,
        };

        Assert.True(RecipeIndexing.IsIndexable(Origin.Catalogue, Visibility.Public, all, ContentSource.Kaggle));
        Assert.False(RecipeIndexing.IsIndexable(Origin.Catalogue, Visibility.Public, all, ContentSource.Gotvach));
        Assert.False(RecipeIndexing.IsIndexable(Origin.Catalogue, Visibility.Private, all, ContentSource.Kaggle));
        Assert.False(RecipeIndexing.IsIndexable(Origin.Catalogue, Visibility.Public, draft, ContentSource.Kaggle));
    }

    [Fact]
    public void IndexedRecipe_IsIndexable_FollowsContentSource()
    {
        var index = new TestCatalogue()
            .Recipe("k", Course.Main, "bg", ["a"], source: ContentSource.Kaggle)
            .Recipe("g", Course.Main, "bg", ["a"], source: ContentSource.Gotvach)
            .Index();

        var feed = new GetSitemapFeedHandler(index).Handle(new SitemapFeedQuery(null, null));

        Assert.Equal(["k"], feed.Items.Select(i => i.Slug));
    }

    // ---- sitemap feed

    private static TestCatalogue Mixed() => new TestCatalogue()
        .Recipe("zeta", Course.Main, "italian", ["a"])
        .Recipe("alpha", Course.Main, "italian", ["a"])
        .Recipe("gotvach", Course.Main, "italian", ["a"], source: ContentSource.Gotvach)
        .Recipe("private", Course.Main, "italian", ["a"], visibility: Visibility.Private)
        .Recipe("pending", Course.Main, "italian", ["a"], visibility: Visibility.Pending)
        .Recipe("draft-en", Course.Main, "italian", ["a"], translations:
        [
            new(Language.Bg, "t", TranslationStatus.Source),
            new(Language.En, "t", TranslationStatus.Draft),
            new(Language.Fi, "t", TranslationStatus.Reviewed),
        ]);

    [Fact]
    public void SitemapFeed_ExcludesGotvachUnlistedAndHidden_AndOrdersBySlug()
    {
        var feed = new GetSitemapFeedHandler(Mixed().Index()).Handle(new SitemapFeedQuery(null, null));

        Assert.Equal(["alpha", "zeta"], feed.Items.Select(i => i.Slug));
        Assert.Equal(2, feed.TotalCount);
        Assert.All(feed.Items, i => Assert.Equal([Language.Bg, Language.En, Language.Fi], i.Languages));
    }

    [Fact]
    public void SitemapFeed_Pages_AreStableAndComplete()
    {
        var catalogue = new TestCatalogue();
        foreach (var key in new[] { "e", "c", "a", "d", "b" })
        {
            catalogue.Recipe(key, Course.Main, "x", ["a"]);
        }

        var handler = new GetSitemapFeedHandler(catalogue.Index());
        var p1 = handler.Handle(new SitemapFeedQuery(1, 2));
        var p2 = handler.Handle(new SitemapFeedQuery(2, 2));
        var p3 = handler.Handle(new SitemapFeedQuery(3, 2));
        var p4 = handler.Handle(new SitemapFeedQuery(4, 2));

        Assert.Equal(["a", "b"], p1.Items.Select(i => i.Slug));
        Assert.Equal(["c", "d"], p2.Items.Select(i => i.Slug));
        Assert.Equal(["e"], p3.Items.Select(i => i.Slug));
        Assert.Empty(p4.Items);
        Assert.All(new[] { p1, p2, p3, p4 }, p => Assert.Equal(5, p.TotalCount));
    }

    [Fact]
    public void SitemapFeed_UpdatedAt_FlowsFromTheRow()
    {
        var at = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var catalogue = new TestCatalogue()
            .Recipe("dated", Course.Main, "x", ["a"], updatedAt: at)
            .Recipe("undated", Course.Main, "x", ["a"]);

        var items = new GetSitemapFeedHandler(catalogue.Index()).Handle(new SitemapFeedQuery(null, null)).Items;

        Assert.Equal(new DateTimeOffset(at), items.Single(i => i.Slug == "dated").UpdatedAt);
        Assert.Null(items.Single(i => i.Slug == "undated").UpdatedAt);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 5000, true)]
    [InlineData(1, 5001, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 10, false)]
    [InlineData(10_001, 10, false)]
    [InlineData(null, null, true)]
    public void SitemapFeedValidator_Bounds(int? page, int? pageSize, bool valid) =>
        Assert.Equal(valid, new SitemapFeedQueryValidator().Validate(new SitemapFeedQuery(page, pageSize)).IsValid);

    // ---- browse

    [Fact]
    public void Browse_FiltersByCuisineAndCourseTogether()
    {
        var catalogue = new TestCatalogue()
            .Recipe("it-main", Course.Main, "italian", ["a"])
            .Recipe("it-dessert", Course.Dessert, "italian", ["a"])
            .Recipe("fr-main", Course.Main, "french", ["a"])
            .Recipe("it-gotvach", Course.Main, "italian", ["a"], source: ContentSource.Gotvach);
        var handler = new BrowseRecipesHandler(catalogue.Index());

        var both = handler.Handle(new BrowseRecipesQuery("italian", Course.Main, null, null), Language.En);
        var cuisine = handler.Handle(new BrowseRecipesQuery("italian", null, null, null), Language.En);
        var course = handler.Handle(new BrowseRecipesQuery(null, Course.Main, null, null), Language.En);
        var all = handler.Handle(new BrowseRecipesQuery(null, null, null, null), Language.En);

        Assert.Equal(["it-main"], both.Items.Select(i => i.Slug));
        Assert.Equal(2, cuisine.TotalCount);
        Assert.Equal(2, course.TotalCount);
        Assert.Equal(3, all.TotalCount);
        Assert.DoesNotContain(all.Items, i => i.Slug == "it-gotvach");
    }

    [Fact]
    public void Browse_ExcludesRecipesNotShownInTheRequestLanguage()
    {
        var catalogue = new TestCatalogue()
            .Recipe("full", Course.Main, "x", ["a"])
            .Recipe("only-en", Course.Main, "x", ["a"], origin: Origin.User,
                translations: [new(Language.En, "t", TranslationStatus.Machine)]);

        var handler = new BrowseRecipesHandler(catalogue.Index());

        Assert.Equal(["full", "only-en"], handler.Handle(new BrowseRecipesQuery(null, null, null, null), Language.En).Items.Select(i => i.Slug).Order());
        Assert.Equal(["full"], handler.Handle(new BrowseRecipesQuery(null, null, null, null), Language.Fi).Items.Select(i => i.Slug));
    }

    [Fact]
    public void Browse_UnknownCuisine_HasZeroTotal()
    {
        var catalogue = new TestCatalogue().Recipe("a", Course.Main, "x", ["a"]);

        var result = new BrowseRecipesHandler(catalogue.Index()).Handle(new BrowseRecipesQuery("nope", null, null, null), Language.En);

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Items);
    }

    [Theory]
    [InlineData(null, null, 100, true)]
    [InlineData(null, null, 101, false)]
    [InlineData(null, null, 0, false)]
    [InlineData("italian", null, null, true)]
    [InlineData("Italian!", null, null, false)]
    [InlineData("it alian", null, null, false)]
    [InlineData(null, (Course)999, null, false)]
    [InlineData(null, Course.Main, null, true)]
    public void BrowseValidator_Rules(string? cuisine, Course? course, int? pageSize, bool valid) =>
        Assert.Equal(valid, new BrowseRecipesQueryValidator().Validate(new BrowseRecipesQuery(cuisine, course, 1, pageSize)).IsValid);

    // ---- facets

    [Fact]
    public void Facets_CountIndexableOnly_AndHonourMinCount()
    {
        var catalogue = new TestCatalogue()
            .Recipe("i1", Course.Main, "italian", ["a"])
            .Recipe("i2", Course.Dessert, "italian", ["a"])
            .Recipe("f1", Course.Main, "french", ["a"])
            .Recipe("g1", Course.Main, "french", ["a"], source: ContentSource.Gotvach)
            .Recipe("g2", Course.Main, "french", ["a"], source: ContentSource.Gotvach);
        var handler = new GetRecipeFacetsHandler(catalogue.Index());

        var all = handler.Handle(new RecipeFacetsQuery(null), Language.En);
        var min2 = handler.Handle(new RecipeFacetsQuery(2), Language.En);

        Assert.Equal(3, all.TotalCount);
        Assert.Equal([("italian", 2), ("french", 1)], all.Cuisines.Select(c => (c.Cuisine, c.Count)));
        Assert.Equal([("italian", 2)], min2.Cuisines.Select(c => (c.Cuisine, c.Count)));
        Assert.Equal([(Course.Main, 2)], min2.Courses.Select(c => (c.Course, c.Count)));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1000, true)]
    [InlineData(0, false)]
    [InlineData(1001, false)]
    [InlineData(null, true)]
    public void FacetsValidator_MinCountBounds(int? minCount, bool valid) =>
        Assert.Equal(valid, new RecipeFacetsQueryValidator().Validate(new RecipeFacetsQuery(minCount)).IsValid);

    // ---- related

    [Fact]
    public void Related_NeverIncludesSelf_AndRanksSameCuisineAboveSameCourse()
    {
        var catalogue = new TestCatalogue()
            .Recipe("self", Course.Main, "italian", ["a"])
            .Recipe("both", Course.Main, "italian", ["a"])
            .Recipe("cuisine", Course.Dessert, "italian", ["a"])
            .Recipe("course", Course.Main, "french", ["a"])
            .Recipe("other", Course.Dessert, "french", ["a"])
            .Recipe("gotvach", Course.Main, "italian", ["a"], source: ContentSource.Gotvach);
        var index = catalogue.Index();

        var related = RelatedRecipes.For(index.Current, TestCatalogue.R("self"), "italian", Course.Main, Language.En);

        Assert.Equal(["both", "cuisine", "course"], related.Select(r => r.Slug));
    }

    [Fact]
    public void Related_RespectsCount_AndZeroCountIsEmpty()
    {
        var catalogue = new TestCatalogue();
        for (var i = 0; i < 10; i++)
        {
            catalogue.Recipe("r" + i, Course.Main, "x", ["a"]);
        }

        var data = catalogue.Index().Current;

        Assert.Equal(6, RelatedRecipes.For(data, TestCatalogue.R("r0"), "x", Course.Main, Language.En).Count);
        Assert.Empty(RelatedRecipes.For(data, TestCatalogue.R("r0"), "x", Course.Main, Language.En, count: 0));
    }
}
