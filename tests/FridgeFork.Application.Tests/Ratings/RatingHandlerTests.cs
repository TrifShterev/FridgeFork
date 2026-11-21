using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Ratings;

/// <summary>An in-memory <see cref="IRecipeRatingStore"/> that keeps one vote per (user, recipe) and counts its calls.</summary>
internal sealed class FakeRecipeRatingStore : IRecipeRatingStore
{
    public Dictionary<(Guid User, Guid Recipe), byte> Votes { get; } = [];

    public int Calls { get; private set; }

    public int MineCalls { get; private set; }

    public Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken)
    {
        Calls++;
        Votes[(userId, recipeId)] = stars;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(Votes.Remove((userId, recipeId)));
    }

    public Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        Calls++;
        MineCalls++;
        return Task.FromResult(Votes.TryGetValue((userId, recipeId), out var stars) ? (byte?)stars : null);
    }

    public Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        Calls++;
        var rows = Votes.Where(v => v.Key.Recipe == recipeId).ToList();
        return Task.FromResult(new RatingTotals(rows.Sum(v => v.Value), rows.Count));
    }

    public Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken)
    {
        Calls++;
        IReadOnlyDictionary<Guid, RatingTotals> all = Votes
            .GroupBy(v => v.Key.Recipe)
            .ToDictionary(g => g.Key, g => new RatingTotals(g.Sum(v => v.Value), g.Count()));
        return Task.FromResult(all);
    }
}

/// <summary>The rate and remove handlers: access, the listed-recipe and own-recipe rules, the DTO and the cache.</summary>
public sealed class RatingHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Me = TestCaller.DefaultUserId;
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Soup = TestCatalogue.R("soup");
    private static readonly Guid MyPie = TestCatalogue.R("mypie");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CatalogueIndex Catalogue() => new TestCatalogue()
        .Recipe("soup", Course.Main, "x", ["b"])
        .Recipe("mypie", Course.Dessert, "x", ["b"], origin: Origin.User)
        .Index();

    private static OwnRecipeCard OwnCard(Guid id) => new(
        id,
        "my-pie",
        Visibility.Public,
        Course.Dessert,
        null,
        20,
        Difficulty.Easy,
        2,
        null,
        1,
        [new OwnRecipeTitle(Language.En, "My pie", TranslationStatus.Machine)]);

    private sealed record Rig(
        FakeRecipeRatingStore Store,
        RecipeRatingCache Cache,
        RateRecipeHandler Rate,
        RemoveRecipeRatingHandler Remove);

    private static Rig Build(TestCaller caller, FakeOwnRecipeCards? own = null, CatalogueIndex? index = null)
    {
        var store = new FakeRecipeRatingStore();
        var cache = new RecipeRatingCache();
        index ??= Catalogue();
        return new Rig(
            store,
            cache,
            new RateRecipeHandler(store, own ?? new FakeOwnRecipeCards(), index, cache, caller, new FixedUtcClock(Now)),
            new RemoveRecipeRatingHandler(store, index, cache, caller));
    }

    [Fact]
    public async Task AGuest_Rating_IsUnauthorized_AndNothingIsWritten()
    {
        var rig = Build(TestCaller.Guest);

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 5), Token));

        ex.IsAuthenticated.ShouldBeFalse();
        rig.Store.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_Removing_IsUnauthorized()
    {
        var rig = Build(TestCaller.Guest);

        await Should.ThrowAsync<AccessDeniedException>(() => rig.Remove.HandleAsync(new RemoveRecipeRatingCommand(Soup), Token));
        rig.Store.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task ARecipeNotInTheIndex_IsNotFound()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Rate.HandleAsync(new RateRecipeCommand(Guid.NewGuid(), 4), Token));
        rig.Store.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task TheAuthorsOwnUserRecipe_IsAConflict_WithTheRatingOwnRecipeCode()
    {
        var own = new FakeOwnRecipeCards();
        own.Cards.Add((Me, OwnCard(MyPie)));
        var rig = Build(TestCaller.At(RoleLevel.User), own);

        var ex = await Should.ThrowAsync<StateConflictException>(() => rig.Rate.HandleAsync(new RateRecipeCommand(MyPie, 5), Token));

        ex.Code.ShouldBe("rating-own-recipe");
        rig.Store.Votes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnotherUsersPublicUserRecipe_CanBeRated()
    {
        var own = new FakeOwnRecipeCards();
        own.Cards.Add((Other, OwnCard(MyPie)));
        var rig = Build(TestCaller.At(RoleLevel.User), own);

        var dto = await rig.Rate.HandleAsync(new RateRecipeCommand(MyPie, 5), Token);

        dto.ShouldBe(new RecipeRatingDto(5.0, 1, 5));
    }

    [Fact]
    public async Task AVote_ReturnsTheDto_AndUpdatesTheCache()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));
        rig.Store.Votes[(Other, Soup)] = 4;
        rig.Store.Votes[(Guid.NewGuid(), Soup)] = 4;

        var dto = await rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 5), Token);

        dto.ShouldBe(new RecipeRatingDto(4.3, 3, 5));
        rig.Store.Votes[(Me, Soup)].ShouldBe((byte)5);
        rig.Cache.Get(Soup).ShouldBe(new RatingTotals(13, 3));
    }

    [Fact]
    public async Task AReVote_ReplacesTheVote()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));
        await rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 5), Token);

        var dto = await rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 2), Token);

        dto.ShouldBe(new RecipeRatingDto(2.0, 1, 2));
        rig.Store.Votes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Remove_DropsTheVote_AndIsIdempotent()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));
        await rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 5), Token);

        var first = await rig.Remove.HandleAsync(new RemoveRecipeRatingCommand(Soup), Token);
        var second = await rig.Remove.HandleAsync(new RemoveRecipeRatingCommand(Soup), Token);

        first.ShouldBe(new RecipeRatingDto(null, 0, null));
        second.ShouldBe(first);
        rig.Cache.Get(Soup).ShouldBe(RatingTotals.None);
    }

    [Fact]
    public async Task Remove_KeepsTheOtherVoters()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));
        rig.Store.Votes[(Other, Soup)] = 3;
        await rig.Rate.HandleAsync(new RateRecipeCommand(Soup, 5), Token);

        var dto = await rig.Remove.HandleAsync(new RemoveRecipeRatingCommand(Soup), Token);

        dto.ShouldBe(new RecipeRatingDto(3.0, 1, null));
    }

    [Fact]
    public async Task Remove_OfAnUnlistedRecipe_ReturnsAnEmptyDto()
    {
        var rig = Build(TestCaller.At(RoleLevel.User));
        var unlisted = Guid.NewGuid();
        rig.Store.Votes[(Me, unlisted)] = 4;

        var dto = await rig.Remove.HandleAsync(new RemoveRecipeRatingCommand(unlisted), Token);

        dto.ShouldBe(new RecipeRatingDto(null, 0, null));
        rig.Store.Votes.ShouldBeEmpty();
    }
}
