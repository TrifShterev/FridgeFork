using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes.GetFeaturedRecipes;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>
/// <see cref="GetFeaturedRecipesHandler"/>: the featured pool (listed, photo, shown in the requested language), the
/// count rules and the random sample. Pure and in memory; every random draw is seeded.
/// </summary>
public sealed class GetFeaturedRecipesTests
{
    private static GetFeaturedRecipesHandler HandlerFor(TestCatalogue catalogue, int seed = 1) =>
        new(catalogue.Index(), new Random(seed));

    private static IReadOnlyList<RecipeCardDto> Run(TestCatalogue catalogue, Language language, int? count = null, int seed = 1) =>
        HandlerFor(catalogue, seed).Handle(new GetFeaturedRecipesQuery(count), language).Items;

    private static IReadOnlyList<string> Slugs(IEnumerable<RecipeCardDto> items) => [.. items.Select(i => i.Slug)];

    /// <summary>A listed catalogue recipe with a well-formed photo key (the default translations: bg Source, en and fi Reviewed).</summary>
    private static TestCatalogue WithPhoto(TestCatalogue catalogue, string key) =>
        catalogue.Recipe(key, Course.Main, "x", ["a"], imageKey: PhotoKey(key));

    /// <summary>Several listed photo recipes, keys r1..rN.</summary>
    private static TestCatalogue Pool(int size)
    {
        var catalogue = new TestCatalogue();
        for (var i = 1; i <= size; i++)
        {
            catalogue = WithPhoto(catalogue, "r" + i);
        }

        return catalogue;
    }

    // ---- the pool: photo

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("recipes/0123456789abcdef0123456789abcdef.jpg")]
    [InlineData("recipes/0123456789ABCDEF0123456789ABCDEF.webp")]
    [InlineData("recipes/0123456789abcdef.webp")]
    [InlineData("recipes/../../secret.webp")]
    [InlineData("https://example.com/photo.webp")]
    [InlineData("recipes/0123456789abcdef0123456789abcdef.webp\n")]
    public void Pool_ExcludesMissingOrMalformedPhotoKeys(string? imageKey)
    {
        var catalogue = new TestCatalogue()
            .Recipe("bad", Course.Main, "x", ["a"], imageKey: imageKey)
            .Recipe("good", Course.Main, "x", ["a"], imageKey: PhotoKey("good"));

        var items = Run(catalogue, Language.En, count: 12);

        Slugs(items).ShouldBe(["good"]);
    }

    [Fact]
    public void EveryCard_HasAnImageUrl_AndTheRequestedLanguage()
    {
        var catalogue = Pool(4);

        var items = Run(catalogue, Language.Fi, count: 12);

        items.Count.ShouldBe(4);
        items.ShouldAllBe(i => i.ImageUrl == MediaKeys.PublicPath(PhotoKey(i.Slug)));
        items.ShouldAllBe(i => i.Language == Language.Fi);
        items.ShouldAllBe(i => i.Coverage == 0 && i.MatchedCount == 0 && i.Missing.Count == 0);
    }

    // ---- the pool: listed

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public void Pool_ExcludesRecipesThatAreNotPublic(Visibility visibility)
    {
        var catalogue = WithPhoto(new TestCatalogue(), "shown")
            .Recipe("hidden", Course.Main, "x", ["a"], visibility: visibility, imageKey: PhotoKey("hidden"));

        Slugs(Run(catalogue, Language.En, count: 12)).ShouldBe(["shown"]);
    }

    [Theory]
    [InlineData(TranslationStatus.Draft, TranslationStatus.Reviewed)]
    [InlineData(TranslationStatus.Machine, TranslationStatus.Reviewed)]
    [InlineData(TranslationStatus.Source, TranslationStatus.Reviewed)]
    [InlineData(TranslationStatus.Reviewed, TranslationStatus.Draft)]
    [InlineData(TranslationStatus.Reviewed, TranslationStatus.Machine)]
    [InlineData(TranslationStatus.Reviewed, TranslationStatus.Source)]
    public void Pool_CatalogueRecipeWithoutReviewedEnglishAndFinnish_IsNotListed(TranslationStatus en, TranslationStatus fi)
    {
        IReadOnlyList<CatalogueRecipeTextRow> translations =
        [
            new(Language.Bg, "bg", TranslationStatus.Source),
            new(Language.En, "en", en),
            new(Language.Fi, "fi", fi),
        ];
        var catalogue = WithPhoto(new TestCatalogue(), "shown")
            .Recipe("unlisted", Course.Main, "x", ["a"], translations: translations, imageKey: PhotoKey("unlisted"));

        Slugs(Run(catalogue, Language.Bg, count: 12)).ShouldBe(["shown"]);
        Slugs(Run(catalogue, Language.En, count: 12)).ShouldBe(["shown"]);
        Slugs(Run(catalogue, Language.Fi, count: 12)).ShouldBe(["shown"]);
    }

    [Fact]
    public void Pool_ExcludesRecipesWithNoRequiredIngredient()
    {
        var catalogue = WithPhoto(new TestCatalogue(), "has-required")
            .Recipe("only-optional", Course.Main, "x", required: [], optional: ["a"], imageKey: PhotoKey("only-optional"));

        Slugs(Run(catalogue, Language.En, count: 12)).ShouldBe(["has-required"]);
    }

    // ---- the pool: language

    [Fact]
    public void Pool_UserRecipeWithMachineFinnishAndSourceBulgarian_ShowsInBgAndFiNotEn()
    {
        IReadOnlyList<CatalogueRecipeTextRow> translations =
        [
            new(Language.Bg, "Бг", TranslationStatus.Source),
            new(Language.Fi, "Fi machine", TranslationStatus.Machine),
        ];
        var catalogue = new TestCatalogue()
            .Recipe("web", Course.Main, "x", ["a"], origin: Origin.User, translations: translations, imageKey: PhotoKey("web"));

        Slugs(Run(catalogue, Language.Bg)).ShouldBe(["web"]);
        Slugs(Run(catalogue, Language.Fi)).ShouldBe(["web"]);
        Run(catalogue, Language.En).ShouldBeEmpty();
    }

    [Fact]
    public void Pool_UserRecipeWithMachineEnglishTitle_ShowsInEnglish()
    {
        IReadOnlyList<CatalogueRecipeTextRow> translations =
        [
            new(Language.Bg, "Бг", TranslationStatus.Source),
            new(Language.En, "En machine", TranslationStatus.Machine),
        ];
        var catalogue = new TestCatalogue()
            .Recipe("user", Course.Main, "x", ["a"], origin: Origin.User, translations: translations, imageKey: PhotoKey("user"));

        Slugs(Run(catalogue, Language.En)).ShouldBe(["user"]);
    }

    [Fact]
    public void Pool_NeverShowsADraftTranslation()
    {
        IReadOnlyList<CatalogueRecipeTextRow> translations =
        [
            new(Language.Bg, "Бг", TranslationStatus.Source),
            new(Language.En, "En draft", TranslationStatus.Draft),
        ];
        var catalogue = new TestCatalogue()
            .Recipe("web", Course.Main, "x", ["a"], origin: Origin.User, translations: translations, imageKey: PhotoKey("web"));

        Run(catalogue, Language.En).ShouldBeEmpty();
        Slugs(Run(catalogue, Language.Bg)).ShouldBe(["web"]);
    }

    // ---- count and sampling

    [Fact]
    public void Count_OmittedDefaultsToThree()
    {
        var items = Run(Pool(6), Language.En, count: null);

        items.Count.ShouldBe(GetFeaturedRecipesQuery.DefaultCount);
        items.Count.ShouldBe(3);
    }

    [Fact]
    public void Count_LargerThanThePool_ReturnsTheWholePool()
    {
        var items = Run(Pool(2), Language.En, count: 12);

        items.Count.ShouldBe(2);
        items.Select(i => i.RecipeId).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public void Count_EmptyPool_ReturnsNoItems()
    {
        var catalogue = new TestCatalogue().Recipe("no-photo", Course.Main, "x", ["a"]);

        var result = HandlerFor(catalogue).Handle(new GetFeaturedRecipesQuery(3), Language.En);

        result.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Sample_ItemsAreDistinct()
    {
        var items = Run(Pool(6), Language.En, count: 6);

        items.Select(i => i.RecipeId).Distinct().Count().ShouldBe(6);
    }

    [Fact]
    public void Sample_EveryEligibleRecipeAppears_OverManyCalls()
    {
        var catalogue = Pool(5);
        var eligible = catalogue.Index().Current.WithPhotoIn(Language.En).Select(r => r.Id).ToHashSet();
        var handler = HandlerFor(catalogue, seed: 7);
        var seen = new HashSet<Guid>();

        for (var call = 0; call < 1000; call++)
        {
            seen.UnionWith(handler.Handle(new GetFeaturedRecipesQuery(1), Language.En).Items.Select(i => i.RecipeId));
        }

        eligible.Count.ShouldBe(5);
        seen.ShouldBe(eligible, ignoreOrder: true);
    }

    [Fact]
    public void Sample_WithASeededRandom_IsDeterministic()
    {
        var catalogue = Pool(12);
        var first = HandlerFor(catalogue, seed: 42);
        var second = HandlerFor(catalogue, seed: 42);

        for (var call = 0; call < 5; call++)
        {
            var a = Slugs(first.Handle(new GetFeaturedRecipesQuery(3), Language.En).Items);
            var b = Slugs(second.Handle(new GetFeaturedRecipesQuery(3), Language.En).Items);
            a.ShouldBe(b);
        }
    }

    [Fact]
    public void Sample_TwoCallsOnALargePool_DifferInOrderOrMembers()
    {
        var handler = HandlerFor(Pool(12), seed: 42);

        var first = Slugs(handler.Handle(new GetFeaturedRecipesQuery(3), Language.En).Items);
        var second = Slugs(handler.Handle(new GetFeaturedRecipesQuery(3), Language.En).Items);

        second.ShouldNotBe(first);
    }

    [Fact]
    public void Handle_BeforeTheIndexLoads_Throws()
    {
        var handler = new GetFeaturedRecipesHandler(new CatalogueIndex(TimeProvider.System), new Random(1));

        Should.Throw<CatalogueNotReadyException>(() => handler.Handle(new GetFeaturedRecipesQuery(null), Language.En));
    }

    [Fact]
    public void Handle_NullQuery_Throws()
    {
        var handler = HandlerFor(Pool(1));

        Should.Throw<ArgumentNullException>(() => handler.Handle(null!, Language.En));
    }
}

/// <summary>Rules of <see cref="GetFeaturedRecipesQueryValidator"/> (count 1..12 when given).</summary>
public sealed class GetFeaturedRecipesValidatorTests
{
    private static readonly GetFeaturedRecipesQueryValidator Validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(12)]
    public void ValidCounts_PassValidation(int? count) =>
        Validator.Validate(new GetFeaturedRecipesQuery(count)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void OutOfRangeCounts_FailOnCount(int count)
    {
        var result = Validator.Validate(new GetFeaturedRecipesQuery(count));

        result.IsValid.ShouldBeFalse();
        result.Errors.Select(e => e.PropertyName).ShouldBe([nameof(GetFeaturedRecipesQuery.Count)]);
    }

    [Fact]
    public void Defaults_AreThreeOfAtMostTwelve() =>
        (GetFeaturedRecipesQuery.DefaultCount, GetFeaturedRecipesQuery.MaxCount).ShouldBe((3, 12));
}
