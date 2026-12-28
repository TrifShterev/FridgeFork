using System.Collections.Frozen;
using System.Collections.Immutable;
using FridgeFork.Application.Abstractions.Comments;

namespace FridgeFork.Application.Comments;

/// <summary>
/// The in-memory public comment count per recipe (AGENTS.md rule 6: recipe cards never query the database for it).
/// <para>
/// Singleton, built like <c>RecipeRatingCache</c>: each version is immutable, a <see cref="FrozenDictionary{TKey, TValue}"/>
/// from the last full load plus a small overlay of per-recipe updates since then (after a comment is posted, deleted or
/// moderated). A full reload keeps only the overlay entries whose read started after the reload's, so a change that lands
/// while the reload query runs is not lost. Before the first load every count is 0.
/// </para>
/// <para>
/// There is <b>no periodic reload</b>: the cache is loaded once after start-up, and everything that changes a public
/// comment count updates it itself: posting and deleting a comment, admin hide, unhide, delete and restore of a comment,
/// admin delete and restore of a recipe (one recipe each), an account's soft-delete, restore or erase and
/// <c>POST /admin/catalogue/reload</c> (<see cref="Ratings.RecipeTotalsReloader"/>: all).
/// </para>
/// </summary>
public sealed class RecipeCommentCountCache
{
    private readonly Lock _writeLock = new();
    private volatile CacheState _state = CacheState.Empty;
    private long _sequence;

    /// <summary>True once the first full load has finished.</summary>
    public bool IsLoaded => _state.IsLoaded;

    /// <summary>The number of recipes with at least one counted comment in the last full load.</summary>
    public int LoadedCount => _state.Loaded.Count;

    /// <summary>The public comment count of <paramref name="recipeId"/>; 0 when none (or before the first load).</summary>
    public int Get(Guid recipeId)
    {
        var state = _state;
        if (state.Overlay.TryGetValue(recipeId, out var updated))
        {
            return updated.Count;
        }

        return state.Loaded.GetValueOrDefault(recipeId);
    }

    /// <summary>Starts a full reload: call it <b>before</b> reading the counts and pass the token to <see cref="Load"/>.</summary>
    public long BeginReload() => BeginRead();

    /// <summary>
    /// Starts reading counts from the store (one recipe or all): returns the read's token. Tokens are unique and growing,
    /// and of two results for the same recipe the one whose read <b>started later</b> wins, whatever order they arrive in.
    /// So a writer that commits, begins a read and applies it is never overwritten by an older read.
    /// </summary>
    public long BeginRead()
    {
        lock (_writeLock)
        {
            return ++_sequence;
        }
    }

    /// <summary>
    /// Replaces every count; per-recipe updates whose read began after <see cref="BeginReload"/> returned
    /// <paramref name="reloadToken"/> stay on top. Ignored when a full load that began later is already in place.
    /// </summary>
    public void Load(IReadOnlyDictionary<Guid, int> counts, long reloadToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var loaded = counts
            .Where(pair => pair.Value > 0)
            .ToFrozenDictionary(pair => pair.Key, pair => pair.Value);
        lock (_writeLock)
        {
            if (_state.LoadToken > reloadToken)
            {
                return;
            }

            var overlay = _state.Overlay.Where(pair => pair.Value.Sequence > reloadToken).ToImmutableDictionary();
            _state = new CacheState(loaded, overlay, IsLoaded: true, LoadToken: reloadToken);
        }
    }

    /// <summary>Sets one recipe's count, as if read just now.</summary>
    public void Update(Guid recipeId, int count) => Update(recipeId, count, BeginRead());

    /// <summary>
    /// Sets one recipe's count, read back from the store after <see cref="BeginRead"/> returned <paramref name="readToken"/>.
    /// Ignored when a later read of this recipe (or a later full load) is already in place.
    /// </summary>
    public void Update(Guid recipeId, int count, long readToken)
    {
        lock (_writeLock)
        {
            var current = _state;
            if (current.LoadToken > readToken
                || (current.Overlay.TryGetValue(recipeId, out var existing) && existing.Sequence > readToken))
            {
                return;
            }

            _state = current with { Overlay = current.Overlay.SetItem(recipeId, new OverlayEntry(Math.Max(count, 0), readToken)) };
        }
    }

    private readonly record struct OverlayEntry(int Count, long Sequence);

    private sealed record CacheState(
        FrozenDictionary<Guid, int> Loaded,
        ImmutableDictionary<Guid, OverlayEntry> Overlay,
        bool IsLoaded,
        long LoadToken)
    {
        public static CacheState Empty { get; } = new(
            FrozenDictionary<Guid, int>.Empty,
            ImmutableDictionary<Guid, OverlayEntry>.Empty,
            IsLoaded: false,
            LoadToken: 0);
    }
}

/// <summary>The best-effort update of one recipe's count after a committed change (comments, admin recipe delete and restore).</summary>
internal static class CommentCounts
{
    /// <summary>
    /// Re-reads the count of <paramref name="recipeId"/> into <paramref name="cache"/>. Does nothing when either is
    /// missing (no reader registered yet). The change is already committed and no periodic reload would repair the count, so
    /// the read ignores the request's cancellation (a client that hangs up must not leave the old count). A failed read is
    /// swallowed: the next comment change of the recipe, <c>POST /admin/catalogue/reload</c> or a restart repairs it.
    /// </summary>
    public static async Task RefreshAsync(
        RecipeCommentCountCache? cache,
        IRecipeCommentCountReader? reader,
        Guid recipeId)
    {
        if (cache is null || reader is null)
        {
            return;
        }

        try
        {
            var token = cache.BeginRead();
            cache.Update(recipeId, await reader.GetCountAsync(recipeId, CancellationToken.None), token);
        }
#pragma warning disable CA1031 // Best effort after the commit: the change itself succeeded.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>
/// Loads the <see cref="RecipeCommentCountCache"/> through <see cref="IRecipeCommentCountReader"/>. Not registered in DI
/// (the reader may not be registered yet): the API's start-up warm-up and <see cref="Ratings.RecipeTotalsReloader"/> build
/// it once the reader exists.
/// </summary>
public sealed class RecipeCommentCountRefresher(IRecipeCommentCountReader reader, RecipeCommentCountCache cache)
{
    /// <summary>Full reload. Returns the number of recipes with at least one counted comment.</summary>
    public async Task<int> ReloadAsync(CancellationToken cancellationToken)
    {
        var token = cache.BeginReload();
        var counts = await reader.GetAllCountsAsync(cancellationToken);
        cache.Load(counts, token);
        return cache.LoadedCount;
    }
}
