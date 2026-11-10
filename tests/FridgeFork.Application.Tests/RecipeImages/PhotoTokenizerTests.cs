using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>The words that a recipe title and a photo title are compared by (pure, no I/O).</summary>
public sealed class PhotoTokenizerTests
{
    [Theory]
    [InlineData("pizza close up", "pizza")]
    [InlineData("tomato top view", "tomato")]
    [InlineData("white bowl", "")]
    [InlineData("the and of with", "")]
    [InlineData("fresh homemade delicious", "")]
    [InlineData("12 345", "")]
    [InlineData("a b c", "")]
    public void StopWords_AndNoise_AreDropped(string text, string expected)
    {
        var tokens = PhotoTokenizer.Tokens(text);

        tokens.ShouldBe(expected.Length == 0 ? Array.Empty<string>() : expected.Split(' '));
    }

    [Theory]
    [InlineData("berries", "berry")]
    [InlineData("tomatoes", "tomato")]
    [InlineData("peas", "pea")]
    [InlineData("eggs", "egg")]
    [InlineData("onions", "onion")]
    [InlineData("hummus", "hummus")]
    [InlineData("couscous", "couscous")]
    public void PluralsAreStemmed_AndSingularsAreKept(string text, string expected)
    {
        PhotoTokenizer.Tokens(text).ShouldBe([expected]);
        PhotoTokenizer.Tokens(expected).ShouldBe([expected]);
    }

    [Fact]
    public void CookieAndCookies_MeetAtTheSameToken()
    {
        PhotoTokenizer.Tokens("cookies").ShouldBe(PhotoTokenizer.Tokens("cookie"));
    }

    [Fact]
    public void Glass_IsNeverStemmedToGlas()
    {
        // "glass" is a stop word (a container), so it contributes no token at all; the plural rule must not turn it into "glas".
        PhotoTokenizer.Tokens("glass").ShouldBeEmpty();
        PhotoTokenizer.Tokens("glasses").ShouldBeEmpty();
        PhotoTokenizer.Tokens("glass of milk").ShouldBe(["milk"]);
    }

    [Theory]
    [InlineData("minced beef", "ground beef")]
    [InlineData("aubergine", "eggplant")]
    [InlineData("courgette", "zucchini")]
    [InlineData("biscuit", "cookie")]
    [InlineData("prawns", "shrimp")]
    public void Synonyms_MeetTheirCanonicalWord(string text, string canonicalEquivalent)
    {
        PhotoTokenizer.Tokens(text).ShouldBe(PhotoTokenizer.Tokens(canonicalEquivalent));
    }

    [Fact]
    public void Tokens_AreLowerCased_SplitOnPunctuation_AndDeduplicated()
    {
        PhotoTokenizer.Tokens("Pizza, PIZZA & Salami!").ShouldBe(["pizza", "salami"]);
    }

    [Fact]
    public void EmptyOrNullText_HasNoTokens()
    {
        PhotoTokenizer.Tokens(null).ShouldBeEmpty();
        PhotoTokenizer.Tokens("   ").ShouldBeEmpty();
    }
}

/// <summary>The rules for stock-photo slugs and the titles made from them.</summary>
public sealed class StockPhotoSlugsTests
{
    [Theory]
    [InlineData("pizza-salami-close-up", "pizza salami close up")]
    [InlineData("Tomato_Soup", "tomato soup")]
    [InlineData("single", "single")]
    public void ToTitle_TurnsTheSlugIntoLowerCaseWords(string slug, string title)
    {
        StockPhotoSlugs.ToTitle(slug).ShouldBe(title);
    }

    [Theory]
    [InlineData("pizza-salami-close-up")]
    [InlineData("a")]
    [InlineData("tomato_soup-2")]
    public void ValidSlugs_AreAccepted(string slug)
    {
        StockPhotoSlugs.IsValid(slug).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a%20b")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("has space")]
    [InlineData("new\nline")]
    public void InvalidSlugs_AreRejected(string? slug)
    {
        StockPhotoSlugs.IsValid(slug).ShouldBeFalse();
    }

    [Fact]
    public void A_SlugOf150Characters_IsAccepted_And151_IsRejected()
    {
        var at150 = new string('a', 150);
        StockPhotoSlugs.IsValid(at150).ShouldBeTrue();
        StockPhotoSlugs.IsValid(at150 + "a").ShouldBeFalse();
    }
}

/// <summary>The inverted index of photo titles and its shortlist (pure, in memory).</summary>
public sealed class PhotoCandidateIndexTests
{
    private static StockPhoto Photo(string slug, string? title = null) =>
        new(slug, title ?? StockPhotoSlugs.ToTitle(slug), new Uri("https://www.foodiesfeed.com/free-food-photo/" + slug), new Uri("https://pub-aaa82e9851064d22b954c3ebbafc9ae6.r2.dev/legacy/masters/" + slug + ".jpg"));

    private static PhotoCandidateIndex Index(params string[] slugs) => PhotoCandidateIndex.Build(slugs.Select(s => Photo(s)));

    [Theory]
    [InlineData("pizza-salami-close-up", "Pizza Salami")]
    [InlineData("berries-yogurt-bowl", "Berry Yogurt")]
    [InlineData("tomatoes-basil", "tomato basil")]
    [InlineData("cookies-plate", "Cookie")]
    [InlineData("aubergine-stew", "Eggplant Stew")]
    public void ExactAndSimilarWording_ShortlistThePhoto_AtScoreOne(string slug, string recipeTitle)
    {
        var index = Index(slug, "unrelated-cake");

        var shortlist = index.Shortlist(recipeTitle, 5, 0.5);

        shortlist.ShouldNotBeEmpty();
        shortlist[0].Photo.Slug.ShouldBe(slug);
        shortlist[0].Score.ShouldBe(1d);
    }

    [Fact]
    public void Plurals_AreMatched_BothWays()
    {
        var index = Index("tomatoes-on-table");

        index.Shortlist("Tomato Soup", 5, 0.1).ShouldNotBeEmpty();
    }

    [Fact]
    public void SynonymsAreMatched()
    {
        var index = Index("aubergine-slices");

        // "grilled" is unknown to the catalogue, so "eggplant" covers about 37% of the title's weight.
        var shortlist = index.Shortlist("Grilled Eggplant", 5, 0.3);

        shortlist.ShouldHaveSingleItem().Photo.Slug.ShouldBe("aubergine-slices");
    }

    [Fact]
    public void OneLetterTypo_ScoresEightTenths()
    {
        var index = Index("cappuccino");

        var shortlist = index.Shortlist("capuccino", 5, 0.5);

        shortlist.ShouldHaveSingleItem().Score.ShouldBe(0.8d);
    }

    [Fact]
    public void UnrelatedTitle_ShortlistsNothing()
    {
        var index = Index("pizza-salami", "tomato-soup");

        index.Shortlist("tiramisu", 5, 0.5).ShouldBeEmpty();
    }

    [Fact]
    public void TitleWithOnlyStopWords_ShortlistsNothing()
    {
        var index = Index("white-bowl-close-up");

        index.Shortlist("the white bowl", 5, 0.0).ShouldBeEmpty();
    }

    [Fact]
    public void MinScore_IsHonoured()
    {
        // "pizza" is common (2 of 2 photos), "salami" is rare (1 of 2): the photo with only "pizza" covers about 42%.
        var index = PhotoCandidateIndex.Build([Photo("pizza-salami"), Photo("pizza")]);

        var strict = index.Shortlist("pizza salami", 5, 0.9);
        strict.Select(s => s.Photo.Slug).ShouldBe(["pizza-salami"]);

        var loose = index.Shortlist("pizza salami", 5, 0.3);
        loose.Select(s => s.Photo.Slug).ShouldBe(["pizza-salami", "pizza"], ignoreOrder: true);
    }

    [Fact]
    public void MinScore_ExactlyAtTheMinimum_IsIncluded()
    {
        var index = Index("tomato-soup");

        index.Shortlist("tomato soup", 5, 1d).ShouldHaveSingleItem();
    }

    [Fact]
    public void Size_CapsTheShortlist()
    {
        var index = Index("pizza-a", "pizza-b", "pizza-c", "pizza-d");

        index.Shortlist("pizza", 2, 0.1).Count.ShouldBe(2);
        index.Shortlist("pizza", 0, 0.1).ShouldBeEmpty();
    }

    [Fact]
    public void TieBreak_FewerWordsFirst()
    {
        // Both cover the whole title; the one with fewer extra words is the more specific photo.
        var index = PhotoCandidateIndex.Build([Photo("pizza-salami-tomato-basil"), Photo("pizza-salami")]);

        var shortlist = index.Shortlist("pizza salami", 5, 0.5);

        shortlist.Select(s => s.Photo.Slug).ShouldBe(["pizza-salami", "pizza-salami-tomato-basil"]);
    }

    [Fact]
    public void TieBreak_ThenBySlug_IsDeterministic()
    {
        var index = PhotoCandidateIndex.Build([Photo("zeta-pizza"), Photo("alpha-pizza")]);

        var shortlist = index.Shortlist("pizza", 5, 0.5);

        shortlist.Select(s => s.Photo.Slug).ShouldBe(["alpha-pizza", "zeta-pizza"]);
    }

    [Fact]
    public void DuplicateSlugs_KeepTheFirstPhoto()
    {
        var index = PhotoCandidateIndex.Build([Photo("dup", "first title"), Photo("dup", "second title")]);

        index.Count.ShouldBe(1);
        index.Find("dup")!.Title.ShouldBe("first title");
        index.Shortlist("second", 5, 0.0).ShouldBeEmpty();
    }

    [Fact]
    public void Find_IsAnExactMatch()
    {
        var index = Index("pizza-salami");

        index.Find("pizza-salami").ShouldNotBeNull();
        index.Find("Pizza-Salami").ShouldBeNull();
        index.Find(null).ShouldBeNull();
    }

    [Fact]
    public void EmptyIndex_ShortlistsNothing()
    {
        PhotoCandidateIndex.Empty.Shortlist("pizza", 5, 0.5).ShouldBeEmpty();
    }
}
