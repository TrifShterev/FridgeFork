using System.Collections.Frozen;
using System.Collections.Immutable;
using FridgeFork.Application.Abstractions.Ratings;

namespace FridgeFork.Application.Ratings;

/// <summary>
/// The in-memory rating totals per recipe (AGENTS.md rule 6: recipe cards never query the database for ratings).
/// <para>
/// Singleton. Each version is immutable: a <see cref="FrozenDictionary{TKey, TValue}"/> from the last full load plus a
/// small overlay of per-vote updates since then. Writers build a new version under a lock and swap the reference, so
/// readers never block and never see a partial update. A full reload replaces both and keeps only the overlay entries whose
/// read started after the reload's, so a vote that lands while the reload query runs is not lost.
/// </para>
/// <para>
/// There is <b>no periodic reload</b> (no worker polls the database; the API runs as one replica). The cache is loaded once
/// after start-up, and everything that changes a counted vote updates it itself: the rating handlers (one recipe), an
/// account's soft-delete, restore or erase (<see cref="RecipeTotalsReloader"/>: the votes of a deleted account stop
/// counting) and <c>POST /admin/catalogue/reload</c> after an import.
/// </para>
/// </summary>
public sealed class RecipeRatingCache
{
    private readonly Lock _writeLock = new();
    private volatile CacheState _state = CacheState.Empty;
    private long _sequence;

    /// <summary>True once the first full load has finished.</summary>
    public bool IsLoaded => _state.IsLoaded;

    /// <summary>The number of recipes with at least one counted vote in the last full load.</summary>
    public int LoadedCount => _state.Loaded.Count;

    /// <summary>The totals of <paramref name="recipeId"/>; <see cref="RatingTotals.None"/> when it has no votes (or before the first load).</summary>
    public RatingTotals Get(Guid recipeId)
    {
        var state = _state;
        if (state.Overlay.TryGetValue(recipeId, out var updated))
        {
            return updated.Totals;
        }

        return state.Loaded.TryGetValue(recipeId, out var totals) ? totals : RatingTotals.None;
    }

    /// <summary>
    /// Starts a full reload: returns the token to pass to <see cref="Load"/>. Call it <b>before</b> reading the totals, so
    /// per-vote updates made while the read runs survive the load.
    /// </summary>
    public long BeginReload() => BeginRead();

    /// <summary>
    /// Starts reading totals from the store (one recipe or all): returns the read's token. Tokens are unique and growing,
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
    /// Replaces every total with <paramref name="totals"/> (recipes with no votes may be absent or have a zero count).
    /// Per-vote updates whose read began after <see cref="BeginReload"/> returned <paramref name="reloadToken"/> are kept on
    /// top. Ignored when a full load that began later is already in place.
    /// </summary>
    public void Load(IReadOnlyDictionary<Guid, RatingTotals> totals, long reloadToken)
    {
        ArgumentNullException.ThrowIfNull(totals);
        var loaded = totals
            .Where(pair => pair.Value.Count > 0)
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

    /// <summary>Sets one recipe's totals, as if read just now.</summary>
    public void Update(Guid recipeId, RatingTotals totals) => Update(recipeId, totals, BeginRead());

    /// <summary>
    /// Sets one recipe's totals after a vote, read back from the store after <see cref="BeginRead"/> returned
    /// <paramref name="readToken"/>. Ignored when a later read of this recipe (or a later full load) is already in place.
    /// </summary>
    public void Update(Guid recipeId, RatingTotals totals, long readToken)
    {
        lock (_writeLock)
        {
            var current = _state;
            if (current.LoadToken > readToken
                || (current.Overlay.TryGetValue(recipeId, out var existing) && existing.Sequence > readToken))
            {
                return;
            }

            var normalized = totals.Count > 0 ? totals : RatingTotals.None;
            _state = current with { Overlay = current.Overlay.SetItem(recipeId, new OverlayEntry(normalized, readToken)) };
        }
    }

    private readonly record struct OverlayEntry(RatingTotals Totals, long Sequence);

    private sealed record CacheState(
        FrozenDictionary<Guid, RatingTotals> Loaded,
        ImmutableDictionary<Guid, OverlayEntry> Overlay,
        bool IsLoaded,
        long LoadToken)
    {
        public static CacheState Empty { get; } = new(
            FrozenDictionary<Guid, RatingTotals>.Empty,
            ImmutableDictionary<Guid, OverlayEntry>.Empty,
            IsLoaded: false,
            LoadToken: 0);
    }
}

/// <summary>
/// Loads the <see cref="RecipeRatingCache"/> through <see cref="IRecipeRatingStore"/>. Scoped (the store is scoped).
/// Used by the API's start-up warm-up, by <see cref="RecipeTotalsReloader"/> and by the rating handlers after each vote.
/// </summary>
public sealed class RecipeRatingCacheRefresher(IRecipeRatingStore store, RecipeRatingCache cache)
{
    /// <summary>Full reload. Returns the number of recipes with at least one counted vote.</summary>
    public async Task<int> ReloadAsync(CancellationToken cancellationToken)
    {
        var token = cache.BeginReload();
        var totals = await store.GetAllTotalsAsync(cancellationToken);
        cache.Load(totals, token);
        return cache.LoadedCount;
    }

    /// <summary>Re-reads one recipe's totals and applies them in-process. Returns them.</summary>
    public async Task<RatingTotals> RefreshAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        var token = cache.BeginRead();
        var totals = await store.GetTotalsAsync(recipeId, cancellationToken);
        cache.Update(recipeId, totals, token);
        return totals;
    }
}
