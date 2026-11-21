using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Ratings;

namespace FridgeFork.Application.Tests.Ratings;

/// <summary>The in-memory rating cache: per-vote updates, full loads and the reload token.</summary>
public sealed class RecipeRatingCacheTests
{
    private static readonly Guid A = Guid.Parse("aaaaaaaa-0000-4000-8000-00000000000a");
    private static readonly Guid B = Guid.Parse("aaaaaaaa-0000-4000-8000-00000000000b");

    private static IReadOnlyDictionary<Guid, RatingTotals> Totals(params (Guid Id, int Sum, int Count)[] rows) =>
        rows.ToDictionary(r => r.Id, r => new RatingTotals(r.Sum, r.Count));

    [Fact]
    public void BeforeTheFirstLoad_EverythingIsNone_AndNotLoaded()
    {
        var cache = new RecipeRatingCache();

        cache.IsLoaded.ShouldBeFalse();
        cache.Get(A).ShouldBe(RatingTotals.None);
    }

    [Fact]
    public void Load_ThenGet_ReturnsTheLoadedTotals()
    {
        var cache = new RecipeRatingCache();

        cache.Load(Totals((A, 9, 2)), cache.BeginReload());

        cache.IsLoaded.ShouldBeTrue();
        cache.Get(A).ShouldBe(new RatingTotals(9, 2));
        cache.Get(B).ShouldBe(RatingTotals.None);
        cache.LoadedCount.ShouldBe(1);
    }

    [Fact]
    public void Update_OverridesTheLoadedValue()
    {
        var cache = new RecipeRatingCache();
        cache.Load(Totals((A, 9, 2)), cache.BeginReload());

        cache.Update(A, new RatingTotals(14, 3));

        cache.Get(A).ShouldBe(new RatingTotals(14, 3));
    }

    [Fact]
    public void ALoad_WithATokenTakenBeforeAnUpdate_KeepsTheUpdate()
    {
        var cache = new RecipeRatingCache();
        var token = cache.BeginReload();
        cache.Update(A, new RatingTotals(5, 1));

        cache.Load(Totals((A, 1, 1), (B, 8, 2)), token);

        cache.Get(A).ShouldBe(new RatingTotals(5, 1));
        cache.Get(B).ShouldBe(new RatingTotals(8, 2));
    }

    [Fact]
    public void ALoad_WithATokenTakenAfterAnUpdate_DropsIt()
    {
        var cache = new RecipeRatingCache();
        cache.Update(A, new RatingTotals(5, 1));
        var token = cache.BeginReload();

        cache.Load(Totals((A, 1, 1)), token);

        cache.Get(A).ShouldBe(new RatingTotals(1, 1));
    }

    [Fact]
    public void ACountOfZero_ReadsAsNone()
    {
        var cache = new RecipeRatingCache();
        cache.Load(Totals((A, 9, 2)), cache.BeginReload());

        cache.Update(A, new RatingTotals(7, 0));

        cache.Get(A).ShouldBe(RatingTotals.None);
    }

    [Fact]
    public void Load_IgnoresRecipesWithAZeroCount()
    {
        var cache = new RecipeRatingCache();

        cache.Load(Totals((A, 0, 0)), cache.BeginReload());

        cache.LoadedCount.ShouldBe(0);
        cache.Get(A).ShouldBe(RatingTotals.None);
    }
}
