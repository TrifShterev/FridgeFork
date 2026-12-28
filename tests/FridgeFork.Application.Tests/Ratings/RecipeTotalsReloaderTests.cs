using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Ratings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Ratings;

/// <summary><see cref="RecipeTotalsReloader"/>: the full reload that nothing does on a timer.</summary>
public sealed class RecipeTotalsReloaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Guid Recipe = Guid.Parse("aaaaaaaa-0000-4000-8000-00000000000a");

    [Fact]
    public async Task AVoteAndAComment_WhileTheFullReloadReads_AreNotLost()
    {
        var store = new GatedStore();
        var counts = new CountReader();
        var ratings = new RecipeRatingCache();
        var comments = new RecipeCommentCountCache();
        var reloader = new RecipeTotalsReloader(ratings, comments, NullLogger<RecipeTotalsReloader>.Instance, store, counts);

        var reload = reloader.ReloadAsync();
        store.Single = new RatingTotals(9, 2);
        await new RecipeRatingCacheRefresher(store, ratings).RefreshAsync(Recipe, Token);
        store.All.SetResult(new Dictionary<Guid, RatingTotals> { [Recipe] = new(1, 1) });

        (await reload).ShouldBeTrue();
        ratings.Get(Recipe).ShouldBe(new RatingTotals(9, 2));
        comments.Get(Recipe).ShouldBe(3);
    }

    [Fact]
    public async Task AFailedRead_KeepsTheOldTotals_StillReloadsTheOther_AndDoesNotThrow()
    {
        var store = new GatedStore();
        store.All.SetException(new InvalidOperationException("down"));
        var ratings = new RecipeRatingCache();
        ratings.Update(Recipe, new RatingTotals(4, 1));
        var comments = new RecipeCommentCountCache();
        var reloader = new RecipeTotalsReloader(ratings, comments, NullLogger<RecipeTotalsReloader>.Instance, store, new CountReader());

        (await reloader.ReloadAsync()).ShouldBeFalse();

        ratings.Get(Recipe).ShouldBe(new RatingTotals(4, 1));
        comments.Get(Recipe).ShouldBe(3);
    }

    private sealed class GatedStore : IRecipeRatingStore
    {
        public TaskCompletionSource<IReadOnlyDictionary<Guid, RatingTotals>> All { get; } = new();

        public RatingTotals Single { get; set; } = RatingTotals.None;

        public Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken) => All.Task;

        public Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(Single);

        public Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult<byte?>(null);
    }

    private sealed class CountReader : IRecipeCommentCountReader
    {
        public Task<IReadOnlyDictionary<Guid, int>> GetAllCountsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [Recipe] = 3 });

        public Task<int> GetCountAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(3);
    }
}
