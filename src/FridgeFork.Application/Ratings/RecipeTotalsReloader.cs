using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Ratings;

/// <summary>
/// Fully reloads the in-memory rating totals and comment counts after a rare change that can touch many recipes at once:
/// an account's soft-delete, restore or erase (the votes of a deleted account do not count, and an erase deletes rows) and
/// <c>POST /admin/catalogue/reload</c> after an import. Nothing reloads these caches on a timer, so every such change must
/// call this <b>after</b> its commit.
/// <para>
/// It cannot lose a live vote or comment: of two results for one recipe the one whose read started later wins
/// (<see cref="RecipeRatingCache.BeginRead"/>), and every writer starts its read after its own commit.
/// </para>
/// Best effort: the change is already committed, so a failure is logged and never thrown, and the request's cancellation is
/// ignored. Scoped (the ports are scoped); a port that is not registered is skipped.
/// </summary>
public sealed partial class RecipeTotalsReloader(
    RecipeRatingCache ratings,
    RecipeCommentCountCache commentCounts,
    ILogger<RecipeTotalsReloader> logger,
    IRecipeRatingStore? ratingStore = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    /// <summary>Reloads both caches, one after the other. Returns false when a read failed (the old totals stay).</summary>
    public async Task<bool> ReloadAsync()
    {
        var ratingsDone = ratingStore is null || await TryAsync(
            "ratings", () => new RecipeRatingCacheRefresher(ratingStore, ratings).ReloadAsync(CancellationToken.None));
        var commentsDone = commentCountReader is null || await TryAsync(
            "comment counts", () => new RecipeCommentCountRefresher(commentCountReader, commentCounts).ReloadAsync(CancellationToken.None));
        return ratingsDone && commentsDone;
    }

    private async Task<bool> TryAsync(string cache, Func<Task<int>> reload)
    {
        try
        {
            await reload();
            return true;
        }
#pragma warning disable CA1031 // The change already committed; a failed cache reload must not fail the response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReloadFailed(logger, ex, cache);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reloading the in-memory {Cache} failed; POST /admin/catalogue/reload (or a restart) repairs them")]
    private static partial void LogReloadFailed(ILogger logger, Exception exception, string cache);
}
