using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary>
/// The photo tiebreak of <see cref="MatchingEngine.Compare"/>: between recipes of the same match quality (same score and
/// coverage) a recipe with a photo ranks first. It never lifts a worse match. Carries into <see cref="MatchingEngine.PickDiverse"/>
/// (round 0) and the course picks of <see cref="MenuBuilder"/>.
/// </summary>
public sealed class PhotoTiebreakTests
{
    private readonly MatchingEngine _engine = new();

    /// <summary>
    /// A "plain" and a "photo" recipe that score the same: both need only <c>a</c> (coverage 1, used +0.02) and take more
    /// than 45 minutes (no time bonus). The photo one takes more minutes and has the higher id, so only the photo can win.
    /// </summary>
    /// <summary>
    /// The keys of the twins, the photo one taking the higher id (ids are fixed MD5 values, so the roles are picked by
    /// comparing them rather than hard-coded).
    /// </summary>
    private static (string Photo, string Plain) TwinKeys() =>
        R("twin-alpha").CompareTo(R("twin-beta")) > 0 ? ("twin-alpha", "twin-beta") : ("twin-beta", "twin-alpha");

    private static TestCatalogue EqualScoreTwins()
    {
        var (photo, plain) = TwinKeys();
        return new TestCatalogue()
            .Recipe(plain, Course.Main, "it", ["a"], minutes: 50)
            .Recipe(photo, Course.Main, "it", ["a"], minutes: 55, imageKey: PhotoKey(photo));
    }

    [Fact]
    public void Rank_EqualScoreAndCoverage_PhotoFirst_EvenWithMoreMinutesAndAHigherId()
    {
        var (photo, plain) = TwinKeys();
        // Arrange guard: the photo recipe must have the higher id, or the test would not prove the photo rule.
        R(photo).CompareTo(R(plain)).ShouldBeGreaterThan(0);
        var catalogue = EqualScoreTwins();

        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        ranked.Select(m => m.Recipe.Id).ShouldBe([R(photo), R(plain)]);
        ranked[0].Score.ShouldBe(ranked[1].Score, 1e-9);
    }

    [Fact]
    public void Rank_PhotoTiebreak_DoesNotDependOnLoadOrder()
    {
        var snapshot = EqualScoreTwins().Snapshot();
        var forward = EqualScoreTwins().Index().Current;
        var backwardIndex = new CatalogueIndex(TimeProvider.System);
        backwardIndex.Load(new CatalogueSnapshot([.. snapshot.Recipes.Reverse()], snapshot.Products));

        var a = _engine.Rank(forward, Fridge("a")).Select(m => m.Recipe.Id).ToList();
        var b = _engine.Rank(backwardIndex.Current, Fridge("a")).Select(m => m.Recipe.Id).ToList();

        var (photo, plain) = TwinKeys();
        b.ShouldBe(a);
        a.ShouldBe([R(photo), R(plain)]);
    }

    [Fact]
    public void Rank_PhotoWithALowerScore_StillRanksBelowABetterRecipeWithoutAPhoto()
    {
        // "photo-partial": needs a and b, has a: coverage 0.5, score 0.5 - 0.08 + 0.02 = 0.44.
        // "plain-full": needs a only: coverage 1, score 1.02.
        var catalogue = new TestCatalogue()
            .Recipe("photo-partial", Course.Main, "x", ["a", "b"], imageKey: PhotoKey("photo-partial"))
            .Recipe("plain-full", Course.Main, "x", ["a"]);

        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        ranked.Select(m => m.Recipe.Id).ShouldBe([R("plain-full"), R("photo-partial")]);
    }

    [Fact]
    public void Compare_CoverageBeatsThePhoto_WhenScoresAreEqual()
    {
        var catalogue = new TestCatalogue()
            .Recipe("photo-lower-coverage", Course.Main, "x", ["a", "b"], imageKey: PhotoKey("photo-lower-coverage"))
            .Recipe("plain-higher-coverage", Course.Main, "x", ["a"]);
        var data = catalogue.Index().Current;
        var photo = new RecipeMatch(data.RecipesById[R("photo-lower-coverage")], 1, 0.5, [], [], 1.0);
        var plain = new RecipeMatch(data.RecipesById[R("plain-higher-coverage")], 1, 1.0, [], [], 1.0);

        MatchingEngine.Compare(plain, photo).ShouldBeLessThan(0);
        MatchingEngine.Compare(photo, plain).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Compare_ScoreDifferenceBeyondTolerance_BeatsThePhoto()
    {
        var (photo, plain) = TwinKeys();
        var data = EqualScoreTwins().Index().Current;
        var photoLower = new RecipeMatch(data.RecipesById[R(photo)], 1, 1.0, [], [], 1.0);
        var plainHigher = new RecipeMatch(data.RecipesById[R(plain)], 1, 1.0, [], [], 1.000001);

        MatchingEngine.Compare(plainHigher, photoLower).ShouldBeLessThan(0);
        MatchingEngine.Compare(photoLower, plainHigher).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Compare_ScoresWithinTolerance_AreTied_SoThePhotoWins()
    {
        var (photoKey, plainKey) = TwinKeys();
        var data = EqualScoreTwins().Index().Current;
        var photo = new RecipeMatch(data.RecipesById[R(photoKey)], 1, 1.0, [], [], 1.0);
        var plain = new RecipeMatch(data.RecipesById[R(plainKey)], 1, 1.0, [], [], 1.0 + 1e-10);

        MatchingEngine.Compare(photo, plain).ShouldBeLessThan(0);
        MatchingEngine.Compare(plain, photo).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void PickDiverse_RoundZero_KeepsThePhotoTiebreakOfTheRanking()
    {
        var catalogue = EqualScoreTwins();
        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        var (photo, plain) = TwinKeys();
        _engine.PickDiverse(ranked, 1).Select(m => m.Recipe.Id).ShouldBe([R(photo)]);
        _engine.PickDiverse(ranked, 2).Select(m => m.Recipe.Id).ShouldBe([R(photo), R(plain)]);
    }

    [Fact]
    public void Menu_CoursePicks_TakeThePhotoRecipeWhenTheScoresTie()
    {
        var catalogue = new TestCatalogue()
            .Recipe("starter-plain", Course.Starter, "it", ["a"], minutes: 50)
            .Recipe("starter-photo", Course.Starter, "it", ["a"], minutes: 55, imageKey: PhotoKey("starter-photo"))
            .Recipe("main-plain", Course.Main, "it", ["a"], minutes: 50)
            .Recipe("main-photo", Course.Main, "it", ["a"], minutes: 55, imageKey: PhotoKey("main-photo"))
            .Recipe("dessert-plain", Course.Dessert, "it", ["a"], minutes: 50)
            .Recipe("dessert-photo", Course.Dessert, "it", ["a"], minutes: 55, imageKey: PhotoKey("dessert-photo"));
        var ranked = _engine.Rank(catalogue.Index().Current, Fridge("a"));

        var menu = new MenuBuilder().Build(ranked, 1).ShouldHaveSingleItem();

        menu.Starter.Recipe.Id.ShouldBe(R("starter-photo"));
        menu.Main.Recipe.Id.ShouldBe(R("main-photo"));
        menu.Dessert.Recipe.Id.ShouldBe(R("dessert-photo"));
    }
}
