using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Ratings;

/// <summary>Where ratings are read: the recipe page, the cards (from the cache) and the capability.</summary>
public sealed class RatingReadModelTests
{
    private static readonly Guid Author = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RecipeId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class StubReader(RecipeDetailRecord record) : IRecipeDetailReader
    {
        public Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken) =>
            Task.FromResult(record.Slug == slug ? record : null);
    }

    private static RecipeDetailRecord Record(Visibility visibility) => new(
        RecipeId,
        "soup",
        Origin.User,
        visibility,
        Course.Starter,
        "x",
        20,
        null,
        null,
        Difficulty.Easy,
        2,
        null,
        null,
        new Dictionary<Language, TranslationStatus>
        {
            [Language.Bg] = TranslationStatus.Source,
            [Language.En] = TranslationStatus.Machine,
            [Language.Fi] = TranslationStatus.Machine,
        },
        new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        new RecipeDetailText(Language.En, "Soup", null, [], []))
    {
        AuthorId = Author,
        AuthorName = "Cook",
    };

    private static (GetRecipeHandler Handler, FakeRecipeRatingStore Store, RecipeRatingCache Cache) Build(
        Visibility visibility,
        ICurrentUser caller)
    {
        var store = new FakeRecipeRatingStore();
        var cache = new RecipeRatingCache();
        cache.Update(RecipeId, new RatingTotals(9, 2));
        return (new GetRecipeHandler(new StubReader(Record(visibility)), new CatalogueIndex(TimeProvider.System), caller, cache, store), store, cache);
    }

    private static Task<RecipeDetailDto?> OpenAsync(GetRecipeHandler handler) =>
        handler.HandleAsync(new GetRecipeQuery("soup", null), Language.En, Token);

    [Fact]
    public async Task AGuest_SeesTheAverage_WithoutAnyStoreRead()
    {
        var (handler, store, _) = Build(Visibility.Public, TestCaller.Guest);

        var dto = await OpenAsync(handler);

        dto.ShouldNotBeNull().Rating.ShouldBe(new RecipeRatingDto(4.5, 2, null));
        store.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task ASignedInStranger_GetsTheirOwnStars()
    {
        var (handler, store, _) = Build(Visibility.Public, TestCaller.At(RoleLevel.User));
        store.Votes[(TestCaller.DefaultUserId, RecipeId)] = 4;

        var dto = await OpenAsync(handler);

        dto.ShouldNotBeNull().Rating.ShouldBe(new RecipeRatingDto(4.5, 2, 4));
    }

    [Fact]
    public async Task ASignedInStranger_WhoHasNotVoted_HasNullStars()
    {
        var (handler, _, _) = Build(Visibility.Public, TestCaller.At(RoleLevel.User));

        (await OpenAsync(handler)).ShouldNotBeNull().Rating!.MyStars.ShouldBeNull();
    }

    [Fact]
    public async Task TheAuthor_GetsNoMyStars_AndNoStoreRead()
    {
        var (handler, store, _) = Build(Visibility.Public, TestCaller.At(RoleLevel.User, Author));
        store.Votes[(Author, RecipeId)] = 5;

        var dto = await OpenAsync(handler);

        dto.ShouldNotBeNull().Rating!.MyStars.ShouldBeNull();
        store.MineCalls.ShouldBe(0);
    }

    [Fact]
    public async Task ANonListedRecipe_HasNoRating()
    {
        var (handler, _, _) = Build(Visibility.Private, TestCaller.At(RoleLevel.User, Author));

        (await OpenAsync(handler)).ShouldNotBeNull().Rating.ShouldBeNull();
    }

    [Fact]
    public void Cards_TakeTheirRatingFromTheCache_WithoutAStoreCall()
    {
        var index = new TestCatalogue().Recipe("soup", Course.Main, "x", ["b"]).Recipe("stew", Course.Main, "x", ["b"]).Index();
        var store = new FakeRecipeRatingStore();
        var cache = new RecipeRatingCache();
        cache.Update(TestCatalogue.R("soup"), new RatingTotals(17, 4));

        var rated = RecipeCards.Plain(index.Current.RecipesById[TestCatalogue.R("soup")], Language.En, cache);
        var unrated = RecipeCards.Plain(index.Current.RecipesById[TestCatalogue.R("stew")], Language.En, cache);
        var withoutCache = RecipeCards.Plain(index.Current.RecipesById[TestCatalogue.R("soup")], Language.En);

        rated.RatingAverage.ShouldBe(4.3);
        rated.RatingCount.ShouldBe(4);
        unrated.RatingAverage.ShouldBeNull();
        unrated.RatingCount.ShouldBe(0);
        withoutCache.RatingAverage.ShouldBeNull();
        store.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void CanRateRecipes_IsFalseForGuests_AndTrueFromUserUp(RoleLevel level, bool expected)
    {
        Capabilities.For(level).CanRateRecipes.ShouldBe(expected);
    }
}
