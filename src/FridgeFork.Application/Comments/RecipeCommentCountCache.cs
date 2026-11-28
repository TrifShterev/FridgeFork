using System.Collections.Frozen;
using System.Collections.Immutable;
using FridgeFork.Application.Abstractions.Comments;

namespace FridgeFork.Application.Comments;

/// <summary>
/// The in-memory public comment count per recipe (AGENTS.md rule 6: recipe cards never query the database for it).
/// <para>
/// Singleton, built like <c>RecipeRatingCache</c>: each version is immutable, a <see cref="FrozenDictionary{TKey, TValue}"/>
/// from the last full load plus a small overlay of per-recipe updates since then (after a comment is posted, deleted or
/// moderated). A full reload (start-up, then every <see cref="ReloadInterval"/>) keeps only the overlay entries written
/// after the reload started, so a change that lands while the reload query runs is not lost. Before the first load every
/// count is 0.
/// </para>
/// </summary>
public sealed class RecipeCommentCountCache
{
    /// <summary>How often the hosted refresher reloads every count.</summary>
    public static readonly TimeSpan ReloadInterval = TimeSpan.FromMinutes(10);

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
    public long BeginReload()
    {
        lock (_writeLock)
        {
            return _sequence;
        }
    }

    /// <summary>Replaces every count; per-recipe updates made after <see cref="BeginReload"/> returned <paramref name="reloadToken"/> stay on top.</summary>
    public void Load(IReadOnlyDictionary<Guid, int> counts, long reloadToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var loaded = counts
            .Where(pair => pair.Value > 0)
            .ToFrozenDictionary(pair => pair.Key, pair => pair.Value);
        lock (_writeLock)
        {
            var overlay = _state.Overlay.Where(pair => pair.Value.Sequence > reloadToken).ToImmutableDictionary();
            _state = new CacheState(loaded, overlay, IsLoaded: true);
        }
    }

    /// <summary>Sets one recipe's count (read back from the store), in-process.</summary>
    public void Update(Guid recipeId, int count)
    {
        lock (_writeLock)
        {
            _sequence++;
            var current = _state;
            _state = current with { Overlay = current.Overlay.SetItem(recipeId, new OverlayEntry(Math.Max(count, 0), _sequence)) };
        }
    }

    private readonly record struct OverlayEntry(int Count, long Sequence);

    private sealed record CacheState(
        FrozenDictionary<Guid, int> Loaded,
        ImmutableDictionary<Guid, OverlayEntry> Overlay,
        bool IsLoaded)
    {
        public static CacheState Empty { get; } = new(
            FrozenDictionary<Guid, int>.Empty,
            ImmutableDictionary<Guid, OverlayEntry>.Empty,
            IsLoaded: false);
    }
}

/// <summary>The comment handlers' best-effort update of one recipe's count after a committed change.</summary>
internal static class CommentCounts
{
    /// <summary>
    /// Re-reads the count of <paramref name="recipeId"/> into <paramref name="cache"/>. Does nothing when either is
    /// missing (no reader registered yet). A failed read is swallowed: the change is already committed and the periodic
    /// reload fixes the count within <see cref="RecipeCommentCountCache.ReloadInterval"/>.
    /// </summary>
    public static async Task RefreshAsync(
        RecipeCommentCountCache? cache,
        IRecipeCommentCountReader? reader,
        Guid recipeId,
        CancellationToken cancellationToken)
    {
        if (cache is null || reader is null)
        {
            return;
        }

        try
        {
            cache.Update(recipeId, await reader.GetCountAsync(recipeId, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Best effort after the commit: the periodic reload repairs the count.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>
/// Loads the <see cref="RecipeCommentCountCache"/> through <see cref="IRecipeCommentCountReader"/>. Not registered in DI
/// (the reader may not be registered yet): the API's hosted refresher builds it in a scope once the reader exists.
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
