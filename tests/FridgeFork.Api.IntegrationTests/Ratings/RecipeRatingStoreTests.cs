using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Ratings;

/// <summary>
/// <see cref="IRecipeRatingStore"/> against SQL Server: the table and its check constraint, the update-then-insert upsert
/// (timestamps, concurrency, foreign keys), the idempotent delete, the caller's own vote, the totals (soft-deleted
/// accounts are left out, and counted again after a restore) and the cascades.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class RecipeRatingStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static readonly DateTime T1 = new(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T2 = new(2026, 11, 19, 11, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    private SqlServerFixture Database { get; } = database;

    public async ValueTask InitializeAsync()
    {
        await Database.ResetAsync(Token);
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(Database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;
        await using var db = Database.CreateDbContext();
        await ShoppingSeed.SeedAsync(db);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- helpers

    private IRecipeRatingStore Store => new RecipeRatingStore(_options);

    private async Task<Guid> NewUserAsync()
    {
        await using var db = Database.CreateDbContext();
        var id = Guid.NewGuid();
        var name = id.ToString("N") + "@ratings.test";
        db.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = name,
            NormalizedEmail = name.ToUpperInvariant(),
            DisplayName = "Voter",
            CreatedAt = T1,
        });
        await db.SaveChangesAsync(Token);
        return id;
    }

    private async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private Task<List<RecipeRating>> RowsAsync(Guid? recipe = null) =>
        WithDbAsync(db => db.RecipeRatings.AsNoTracking().Where(r => recipe == null || r.RecipeId == recipe).ToListAsync(Token));

    private Task SetDeletedAsync(Guid user, DateTime? deletedAt) =>
        WithDbAsync(db => db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, deletedAt), Token));

    // ---------------------------------------------------------------- the table

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task TheCheckConstraint_RejectsStarsOutsideOneToFive(int stars)
    {
        var user = await NewUserAsync();

        var ex = await Should.ThrowAsync<Exception>(() => WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO RecipeRatings (UserId, RecipeId, Stars, CreatedAt, UpdatedAt) VALUES ({user}, {ShoppingSeed.Soup}, {stars}, {T1}, {T1})",
            Token)));

        (ex.InnerException?.Message ?? ex.Message).ShouldContain("CK_RecipeRatings_Stars");
    }

    // ---------------------------------------------------------------- upsert

    [Fact]
    public async Task TheFirstVote_Inserts_WithCreatedAtEqualToUpdatedAt()
    {
        var user = await NewUserAsync();

        await Store.UpsertAsync(user, ShoppingSeed.Soup, 4, T1, Token);

        var row = (await RowsAsync()).ShouldHaveSingleItem();
        row.UserId.ShouldBe(user);
        row.RecipeId.ShouldBe(ShoppingSeed.Soup);
        row.Stars.ShouldBe((byte)4);
        row.CreatedAt.ShouldBe(T1);
        row.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public async Task ASecondVote_UpdatesStarsAndUpdatedAt_AndKeepsCreatedAt()
    {
        var user = await NewUserAsync();
        await Store.UpsertAsync(user, ShoppingSeed.Soup, 4, T1, Token);

        await Store.UpsertAsync(user, ShoppingSeed.Soup, 2, T2, Token);

        var row = (await RowsAsync()).ShouldHaveSingleItem();
        row.Stars.ShouldBe((byte)2);
        row.CreatedAt.ShouldBe(T1);
        row.UpdatedAt.ShouldBe(T2);
    }

    [Fact]
    public async Task ConcurrentUpserts_OfOneUser_LeaveOneRow_AndThrowNothing()
    {
        var user = await NewUserAsync();

        await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => Store.UpsertAsync(user, ShoppingSeed.Soup, (byte)(1 + (i % 5)), T1.AddSeconds(i), Token)));

        var rows = await RowsAsync();
        rows.Count.ShouldBe(1);
        rows[0].Stars.ShouldBeInRange((byte)1, (byte)5);
    }

    [Fact]
    public async Task AMissingRecipe_IsEntityNotFound()
    {
        var user = await NewUserAsync();

        await Should.ThrowAsync<EntityNotFoundException>(() => Store.UpsertAsync(user, Guid.NewGuid(), 3, T1, Token));
        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingUser_IsEntityNotFound()
    {
        await Should.ThrowAsync<EntityNotFoundException>(() => Store.UpsertAsync(Guid.NewGuid(), ShoppingSeed.Soup, 3, T1, Token));
        (await RowsAsync()).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- delete and read mine

    [Fact]
    public async Task Delete_ReturnsTrueThenFalse()
    {
        var user = await NewUserAsync();
        await Store.UpsertAsync(user, ShoppingSeed.Soup, 5, T1, Token);

        (await Store.DeleteAsync(user, ShoppingSeed.Soup, Token)).ShouldBeTrue();
        (await Store.DeleteAsync(user, ShoppingSeed.Soup, Token)).ShouldBeFalse();
        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_TouchesOnlyTheCallersRow()
    {
        var ann = await NewUserAsync();
        var bob = await NewUserAsync();
        await Store.UpsertAsync(ann, ShoppingSeed.Soup, 5, T1, Token);
        await Store.UpsertAsync(bob, ShoppingSeed.Soup, 3, T1, Token);

        await Store.DeleteAsync(ann, ShoppingSeed.Soup, Token);

        (await RowsAsync()).ShouldHaveSingleItem().UserId.ShouldBe(bob);
    }

    [Fact]
    public async Task GetMine_IsNullWithoutAVote_AndTheStarsWithOne()
    {
        var user = await NewUserAsync();
        var other = await NewUserAsync();
        await Store.UpsertAsync(other, ShoppingSeed.Soup, 1, T1, Token);

        (await Store.GetMineAsync(user, ShoppingSeed.Soup, Token)).ShouldBeNull();
        await Store.UpsertAsync(user, ShoppingSeed.Soup, 4, T1, Token);
        (await Store.GetMineAsync(user, ShoppingSeed.Soup, Token)).ShouldBe((byte)4);
    }

    // ---------------------------------------------------------------- totals

    [Fact]
    public async Task Totals_AreCorrectAcrossSeveralVoters_AndEmptyForAnUnratedRecipe()
    {
        foreach (var stars in new byte[] { 5, 4, 4 })
        {
            await Store.UpsertAsync(await NewUserAsync(), ShoppingSeed.Soup, stars, T1, Token);
        }

        (await Store.GetTotalsAsync(ShoppingSeed.Soup, Token)).ShouldBe(new RatingTotals(13, 3));
        (await Store.GetTotalsAsync(ShoppingSeed.Pasta, Token)).ShouldBe(RatingTotals.None);
    }

    [Fact]
    public async Task Totals_LeaveOutSoftDeletedAccounts_AndCountThemAgainAfterARestore()
    {
        var ann = await NewUserAsync();
        var bob = await NewUserAsync();
        await Store.UpsertAsync(ann, ShoppingSeed.Soup, 5, T1, Token);
        await Store.UpsertAsync(bob, ShoppingSeed.Soup, 1, T1, Token);

        await SetDeletedAsync(bob, T2);
        (await Store.GetTotalsAsync(ShoppingSeed.Soup, Token)).ShouldBe(new RatingTotals(5, 1));
        (await Store.GetAllTotalsAsync(Token))[ShoppingSeed.Soup].ShouldBe(new RatingTotals(5, 1));

        await SetDeletedAsync(bob, null);
        (await Store.GetTotalsAsync(ShoppingSeed.Soup, Token)).ShouldBe(new RatingTotals(6, 2));
    }

    [Fact]
    public async Task Totals_OfARecipeWhoseOnlyVoterIsDeleted_AreNone_AndAbsentFromAll()
    {
        var ann = await NewUserAsync();
        await Store.UpsertAsync(ann, ShoppingSeed.Soup, 5, T1, Token);
        await SetDeletedAsync(ann, T2);

        (await Store.GetTotalsAsync(ShoppingSeed.Soup, Token)).ShouldBe(RatingTotals.None);
        (await Store.GetAllTotalsAsync(Token)).ShouldNotContainKey(ShoppingSeed.Soup);
    }

    [Fact]
    public async Task GetAllTotals_LeavesOutUnratedRecipes_AndMatchesGetTotals()
    {
        var ann = await NewUserAsync();
        var bob = await NewUserAsync();
        await Store.UpsertAsync(ann, ShoppingSeed.Soup, 5, T1, Token);
        await Store.UpsertAsync(bob, ShoppingSeed.Soup, 2, T1, Token);
        await Store.UpsertAsync(bob, ShoppingSeed.Pasta, 4, T1, Token);

        var all = await Store.GetAllTotalsAsync(Token);

        all.Count.ShouldBe(2);
        all[ShoppingSeed.Soup].ShouldBe(await Store.GetTotalsAsync(ShoppingSeed.Soup, Token));
        all[ShoppingSeed.Pasta].ShouldBe(await Store.GetTotalsAsync(ShoppingSeed.Pasta, Token));
        all[ShoppingSeed.Soup].ShouldBe(new RatingTotals(7, 2));
    }

    // ---------------------------------------------------------------- cascades

    [Fact]
    public async Task DeletingARecipe_CascadesToItsRatings()
    {
        var user = await NewUserAsync();
        await Store.UpsertAsync(user, ShoppingSeed.Soup, 5, T1, Token);
        await Store.UpsertAsync(user, ShoppingSeed.Pasta, 3, T1, Token);

        await WithDbAsync(db => db.Recipes.Where(r => r.Id == ShoppingSeed.Soup).ExecuteDeleteAsync(Token));

        (await RowsAsync()).ShouldHaveSingleItem().RecipeId.ShouldBe(ShoppingSeed.Pasta);
    }

    [Fact]
    public async Task DeletingAUser_CascadesToTheirRatings()
    {
        var ann = await NewUserAsync();
        var bob = await NewUserAsync();
        await Store.UpsertAsync(ann, ShoppingSeed.Soup, 5, T1, Token);
        await Store.UpsertAsync(bob, ShoppingSeed.Soup, 3, T1, Token);

        await WithDbAsync(db => db.Users.Where(u => u.Id == ann).ExecuteDeleteAsync(Token));

        (await RowsAsync()).ShouldHaveSingleItem().UserId.ShouldBe(bob);
    }
}
