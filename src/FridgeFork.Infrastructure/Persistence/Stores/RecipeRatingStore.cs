using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Recipe star ratings (see <see cref="IRecipeRatingStore"/>). Every write commits on its own, on a private context,
/// through the execution strategy. Upsert is update-then-insert (no MERGE); a primary-key violation from a concurrent
/// insert is retried as an update, so the last write wins and there is never a second row. Totals count only votes of
/// accounts that are not soft-deleted. All values are SQL parameters.
/// </summary>
public sealed class RecipeRatingStore(DbContextOptions<FridgeForkDbContext> options) : IRecipeRatingStore
{
    private const int MaxAttempts = 3;

    public async Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(ct => UpsertOnceAsync(db, userId, recipeId, stars, nowUtc, ct), cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            var message = (ex.InnerException ?? ex).Message;
            throw message.Contains("AspNetUsers", StringComparison.Ordinal)
                ? new EntityNotFoundException("User", "current")
                : new EntityNotFoundException("Recipe", recipeId.ToString());
        }
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var removed = await db.RecipeRatings
            .Where(r => r.UserId == userId && r.RecipeId == recipeId)
            .ExecuteDeleteAsync(cancellationToken);
        return removed > 0;
    }

    public async Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.RecipeRatings.AsNoTracking()
            .Where(r => r.UserId == userId && r.RecipeId == recipeId)
            .Select(r => (byte?)r.Stars)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await Counted(db)
            .Where(r => r.RecipeId == recipeId)
            .GroupBy(r => r.RecipeId)
            .Select(g => new { Sum = g.Sum(x => (int)x.Stars), Count = g.Count() })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? RatingTotals.None : new RatingTotals(row.Sum, row.Count);
    }

    public async Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await Counted(db)
            .GroupBy(r => r.RecipeId)
            .Select(g => new { RecipeId = g.Key, Sum = g.Sum(x => (int)x.Stars), Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.RecipeId, r => new RatingTotals(r.Sum, r.Count));
    }

    // Votes of accounts that are not soft-deleted.
    private static IQueryable<RecipeRating> Counted(FridgeForkDbContext db) =>
        db.RecipeRatings.AsNoTracking()
            .Where(r => db.Users.Any(u => u.Id == r.UserId && u.DeletedAt == null));

    private static async Task UpsertOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        Guid recipeId,
        byte stars,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            var updated = await db.RecipeRatings
                .Where(r => r.UserId == userId && r.RecipeId == recipeId)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(r => r.Stars, stars).SetProperty(r => r.UpdatedAt, nowUtc),
                    cancellationToken);
            if (updated > 0)
            {
                return;
            }

            try
            {
                db.RecipeRatings.Add(new RecipeRating
                {
                    UserId = userId,
                    RecipeId = recipeId,
                    Stars = stars,
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc,
                });
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts
                && SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation)
            {
                // A concurrent insert won: loop and update its row instead.
            }
        }
    }
}
