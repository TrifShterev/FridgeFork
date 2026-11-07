using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// The stock-photo catalogue as a <see cref="PhotoCandidateIndex"/>, loaded once from <see cref="IPhotoCatalogSource"/> and
/// fetched again after <see cref="FoodiesFeedOptions.CatalogTtl"/> (singleton, safe for concurrent callers: one load at a
/// time, the others wait for it). When a refresh fails the previous index is kept and the next attempt comes after 15
/// minutes; when there is no index yet the failure reaches the caller, which retries with back-off.
/// </summary>
public sealed partial class PhotoCatalogCache(
    IPhotoCatalogSource source,
    RecipeImageOptions options,
    TimeProvider clock,
    ILogger<PhotoCatalogCache> logger) : IDisposable
{
    private static readonly TimeSpan RefreshRetryDelay = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Loaded? _current;

    /// <summary>True once an index has been loaded.</summary>
    public bool IsLoaded => _current is not null;

    /// <summary>The index, loading or refreshing it when needed.</summary>
    public async Task<PhotoCandidateIndex> GetAsync(CancellationToken cancellationToken)
    {
        var current = _current;
        if (current is not null && !IsExpired(current))
        {
            return current.Index;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            current = _current;
            if (current is not null && !IsExpired(current))
            {
                return current.Index;
            }

            try
            {
                var photos = new List<StockPhoto>();
                await foreach (var photo in source.StreamPhotosAsync(cancellationToken))
                {
                    photos.Add(photo);
                }

                if (photos.Count == 0)
                {
                    throw new InvalidOperationException("The photo source returned no usable photos.");
                }

                var index = PhotoCandidateIndex.Build(photos);
                _current = new Loaded(index, clock.GetUtcNow());
                LogLoaded(logger, index.Count);
                return index;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && current is not null)
            {
                // Keep serving the previous catalogue; ask the source again later.
                var ttl = options.FoodiesFeed.CatalogTtl;
                var retry = ttl < RefreshRetryDelay ? ttl : RefreshRetryDelay;
                _current = current with { LoadedAt = clock.GetUtcNow() - ttl + retry };
                LogRefreshFailed(logger, ex, retry.TotalMinutes);
                return current.Index;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private bool IsExpired(Loaded loaded) => clock.GetUtcNow() - loaded.LoadedAt >= options.FoodiesFeed.CatalogTtl;

    private sealed record Loaded(PhotoCandidateIndex Index, DateTimeOffset LoadedAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stock photo catalogue loaded: {PhotoCount} photos")]
    private static partial void LogLoaded(ILogger logger, int photoCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the stock photo catalogue failed; keeping the previous one and trying again in {RetryMinutes} min")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception, double retryMinutes);
}
