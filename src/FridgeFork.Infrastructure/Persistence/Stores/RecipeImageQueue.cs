using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The work list of the recipe-photo backfill. Reads are no-tracking projections of three columns. Writes are
/// set-based <c>ExecuteUpdateAsync</c> statements that touch only the photo columns, so they never overwrite a concurrent
/// admin edit of other fields; the SQL Server rowversion still moves, so an admin who loaded the recipe earlier gets the
/// normal ETag conflict and reloads (nothing is lost). <c>UpdatedAt</c> is deliberately not bumped by these system
/// writes: no cache key or ETag is derived from it, and bumping it for the whole catalogue would bury real edits in the
/// admin list, which is sorted by it.
/// </summary>
public sealed class RecipeImageQueue(FridgeForkDbContext db) : IRecipeImageQueue
{
    /// <summary>Attempts of the compare-and-swap in <see cref="SetImageAsync"/> before giving up on a contended row.</summary>
    private const int MaxSwapAttempts = 3;

    public async Task<IReadOnlyList<PendingRecipeImage>> GetPendingAsync(
        int take,
        DateTimeOffset retryBefore,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        // Same audience as the catalogue index (Public, not deleted), so no downloads are spent on hidden or rejected
        // user recipes. ImageKey/DeletedAt match the filter of IX_Recipes_ImageSearchStatus_ImageSearchedAt.
        // Ordered by Id: stable while the set of pending recipes is unchanged.
        var rows = await db.Recipes
            .AsNoTracking()
            .Where(r => r.ImageKey == null
                && r.DeletedAt == null
                && r.Visibility == Visibility.Public
                && (r.ImageSearchStatus == RecipeImageSearchStatus.NotSearched
                    || ((r.ImageSearchStatus == RecipeImageSearchStatus.NoMatch || r.ImageSearchStatus == RecipeImageSearchStatus.Failed)
                        && (r.ImageSearchedAt == null || r.ImageSearchedAt < retryBefore)))
                && r.Translations.Any(t => t.Lang == Language.En && t.Title != ""))
            .OrderBy(r => r.Id)
            .Take(take)
            .Select(r => new
            {
                RecipeId = r.Id,
                TitleEn = r.Translations.Where(t => t.Lang == Language.En).Select(t => t.Title).First(),
                r.Course,
            })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(r => new PendingRecipeImage(r.RecipeId, r.TitleEn, r.Course))];
    }

    /// <remarks>
    /// Reads the current key, then updates with <c>ImageKey</c> still equal to what was read (compare-and-swap), so the
    /// returned previous key is exactly the one this call replaced even when two writers race. A lost swap re-reads and
    /// retries; a missing or deleted recipe returns null without writing.
    /// </remarks>
    public async Task<RecipeImageSwap> SetImageAsync(
        Guid recipeId,
        string imageKey,
        string attribution,
        string sourceUrl,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(imageKey);
        ArgumentException.ThrowIfNullOrEmpty(attribution);
        ArgumentException.ThrowIfNullOrEmpty(sourceUrl);

        for (var attempt = 0; attempt < MaxSwapAttempts; attempt++)
        {
            var current = await db.Recipes
                .AsNoTracking()
                .Where(r => r.Id == recipeId && r.DeletedAt == null && r.ImageSearchStatus != RecipeImageSearchStatus.Uploaded)
                .Select(r => new { r.ImageKey })
                .FirstOrDefaultAsync(cancellationToken);
            if (current is null)
            {
                // Missing, soft-deleted, or an admin upload (also when it won a lost swap): never replaced.
                return RecipeImageSwap.NotApplied;
            }

            var previous = current.ImageKey;
            var changed = await db.Recipes
                .Where(r => r.Id == recipeId && r.DeletedAt == null && r.ImageKey == previous
                    && r.ImageSearchStatus != RecipeImageSearchStatus.Uploaded)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(r => r.ImageKey, imageKey)
                        .SetProperty(r => r.ImageAttribution, attribution)
                        .SetProperty(r => r.ImageSourceUrl, sourceUrl)
                        .SetProperty(r => r.ImageSearchStatus, RecipeImageSearchStatus.Matched)
                        .SetProperty(r => r.ImageSearchedAt, at),
                    cancellationToken);
            if (changed > 0)
            {
                return RecipeImageSwap.AppliedOver(previous);
            }
        }

        throw new InvalidOperationException($"Recipe {recipeId} changed its photo concurrently {MaxSwapAttempts} times.");
    }

    public async Task MarkAsync(Guid recipeId, RecipeImageSearchStatus status, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (status is RecipeImageSearchStatus.Matched)
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Use SetImageAsync to record a found photo.");
        }

        // Only a recipe that still has no photo is marked; a photo set meanwhile must keep its Matched status.
        await db.Recipes
            .Where(r => r.Id == recipeId && r.DeletedAt == null && r.ImageKey == null
                && r.ImageSearchStatus != RecipeImageSearchStatus.Uploaded)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(r => r.ImageSearchStatus, status)
                    .SetProperty(r => r.ImageSearchedAt, at),
                cancellationToken);
    }
}
