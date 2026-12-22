using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The reference-food index of the admin candidate search, cached in memory (singleton). It is built lazily on the first use and
/// rebuilt after <see cref="MaxAge"/> (an import runs in another process, so the API cannot know about it) or after
/// <see cref="Invalidate"/>. Nothing touches the database at construction or at start-up (the build runs <c>Program.cs</c> without one).
/// </summary>
public sealed class NutritionFoodIndexCache(IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>How long a loaded index is used before it is rebuilt.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    private sealed record Snapshot(NutritionFoodIndex Index, DateTimeOffset LoadedAt);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Snapshot? _current;

    /// <summary>The index, loading it when there is none or it is older than <see cref="MaxAge"/>.</summary>
    public async Task<NutritionFoodIndex> GetAsync(CancellationToken cancellationToken)
    {
        if (Fresh() is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Fresh() is { } again)
            {
                return again;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FridgeForkDbContext>();
            var index = await NutritionFoodIndex.LoadAsync(db, cancellationToken);
            _current = new Snapshot(index, time.GetUtcNow());
            return index;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the cached index; the next <see cref="GetAsync"/> rebuilds it.</summary>
    public void Invalidate() => _current = null;

    private NutritionFoodIndex? Fresh() =>
        _current is { } snapshot && time.GetUtcNow() - snapshot.LoadedAt < MaxAge ? snapshot.Index : null;
}
