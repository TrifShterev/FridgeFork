using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Routing;

/// <summary>
/// The real <see cref="IAiRouteProvider"/>: an in-memory snapshot of the managed AI configuration.
/// <list type="bullet">
/// <item><b>Lazy.</b> Nothing is read at start-up (the OpenAPI build runs <c>Program.cs</c> without a database or network). The first
/// call loads the snapshot; no call after that touches the database.</item>
/// <item><b>Fresh.</b> <see cref="Invalidate"/> (after this instance's own write) reloads on the next call; otherwise at most every
/// <see cref="AiRoutingOptions.VersionCheckInterval"/> (30 s) one cheap query reads <c>ConfigVersion</c>, and the snapshot is reloaded only when it changed, so several replicas pick up changes.</item>
/// <item><b>Safe.</b> When the database fails, the last good snapshot stays in use. With no snapshot at all, the effective options are used in memory.</item>
/// <item><b>Optional store.</b> <see cref="IAiConfigStore"/> is resolved from a fresh scope per read and may be missing (unit tests, the benchmark, hosts
/// without persistence): then the options are used in memory, exactly as before the router existed.</item>
/// <item><b>Seeding.</b> With <see cref="AiRoutingOptions.SeedIfEmpty"/> (the API) an empty store is seeded from the effective options.
/// Without it (the importer) the seed stays in memory and one warning is logged. A seed is never applied over existing rows.</item>
/// </list>
/// </summary>
public sealed partial class AiRouteProvider(
    IOptions<AiOptions> options,
    IOptions<AiRoutingOptions> routing,
    IServiceProvider services,
    TimeProvider timeProvider,
    ILogger<AiRouteProvider> logger) : IAiRouteProvider, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private State? _state;
    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private volatile bool _stale;
    private int _warnedNoStore;
    private int _warnedDrift;

    /// <inheritdoc />
    public async ValueTask<AiRoute> GetRouteAsync(string featureKey, CancellationToken cancellationToken = default)
    {
        var state = await GetStateAsync(cancellationToken);
        return state.RouteOf(featureKey);
    }

    /// <inheritdoc />
    public ValueTask<AiRoute> GetRouteAsync(AiTask task, CancellationToken cancellationToken = default) =>
        GetRouteAsync(AiFeatureCatalog.ForTask(task).Key, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<AiRoute> GetBatchRouteAsync(string featureKey, CancellationToken cancellationToken = default)
    {
        if (AiFeatureCatalog.Get(featureKey).Mode != AiExecutionMode.Batch)
        {
            throw new ArgumentException($"'{featureKey}' is not a batch feature.", nameof(featureKey));
        }

        return await GetRouteAsync(featureKey, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<AiGlobalSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        (await GetStateAsync(cancellationToken)).Snapshot.Settings;

    /// <inheritdoc />
    public void Invalidate() => _stale = true;

    public void Dispose() => _lock.Dispose();

    private async ValueTask<State> GetStateAsync(CancellationToken cancellationToken)
    {
        var state = Volatile.Read(ref _state);
        var now = timeProvider.GetUtcNow();
        if (state is not null && !_stale && now - _lastCheck < routing.Value.VersionCheckInterval)
        {
            return state;
        }

        if (state is null)
        {
            await _lock.WaitAsync(cancellationToken);
        }
        else if (!await _lock.WaitAsync(0, cancellationToken))
        {
            // Another caller is refreshing: keep using the current snapshot.
            return state;
        }

        try
        {
            state = Volatile.Read(ref _state);
            now = timeProvider.GetUtcNow();
            if (state is not null && !_stale && now - _lastCheck < routing.Value.VersionCheckInterval)
            {
                return state;
            }

            var next = await LoadAsync(state, cancellationToken);
            _stale = false;
            _lastCheck = timeProvider.GetUtcNow();
            Volatile.Write(ref _state, next);
            return next;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<State> LoadAsync(State? current, CancellationToken cancellationToken)
    {
        var scopeFactory = services.GetService<IServiceScopeFactory>();
        if (scopeFactory is null)
        {
            return current ?? InMemory(noStore: true);
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetService<IAiConfigStore>();
        if (store is null)
        {
            return current ?? InMemory(noStore: true);
        }

        try
        {
            // Unchanged? One cheap query.
            if (!_stale && current is { FromStore: true }
                && await store.GetConfigVersionAsync(cancellationToken) is { } version
                && version == current.Snapshot.ConfigVersion)
            {
                return current;
            }

            var snapshot = await store.LoadAsync(cancellationToken);
            if (snapshot is null)
            {
                if (!routing.Value.SeedIfEmpty)
                {
                    LogEmptyStore(logger);
                    return current is { FromStore: true } ? current : InMemory(noStore: false);
                }

                var seed = AiConfigSeeder.Build(options.Value.OpenRouter, timeProvider.GetUtcNow());
                var seeded = await store.SeedIfEmptyAsync(seed, cancellationToken);
                snapshot = await store.LoadAsync(cancellationToken) ?? seed;
                LogSeeded(logger, seeded);
            }

            var missingRoutes = AiConfigSeeder.MissingRoutes(options.Value.OpenRouter, snapshot, timeProvider.GetUtcNow());
            if (missingRoutes.Count > 0 && await store.AddMissingRoutesAsync(missingRoutes, cancellationToken) > 0)
            {
                snapshot = await store.LoadAsync(cancellationToken) ?? snapshot;
            }

            WarnOnDrift(snapshot);
            return new State(snapshot, AiRouteResolver.ResolveAll(snapshot), fromStore: true, options.Value.OpenRouter, timeProvider.GetUtcNow());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogLoadFailed(logger, ex);
            return current ?? InMemory(noStore: false);
        }
    }

    private State InMemory(bool noStore)
    {
        if (noStore)
        {
            if (Interlocked.Exchange(ref _warnedNoStore, 1) == 0)
            {
                LogNoStore(logger);
            }
        }

        var snapshot = AiConfigSeeder.Build(options.Value.OpenRouter, timeProvider.GetUtcNow());
        return new State(snapshot, AiRouteResolver.ResolveAll(snapshot), fromStore: false, options.Value.OpenRouter, timeProvider.GetUtcNow());
    }

    private void WarnOnDrift(AiConfigSnapshot managed)
    {
        var drift = AiConfigSeeder.DescribeDrift(options.Value.OpenRouter, managed);
        if (drift.Count > 0 && Interlocked.Exchange(ref _warnedDrift, 1) == 0)
        {
            LogDrift(logger, drift.Count, string.Join("; ", drift));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI configuration {Outcome}: the managed configuration is now in use")]
    private static partial void LogSeededCore(ILogger logger, string outcome);

    private static void LogSeeded(ILogger logger, bool seeded) => LogSeededCore(logger, seeded ? "seeded from the effective options" : "already seeded by another instance");

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI configuration store is empty and this host does not seed it (the importer never does): using Ai:OpenRouter options in memory")]
    private static partial void LogEmptyStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No AI configuration store is registered: using Ai:OpenRouter options in memory")]
    private static partial void LogNoStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the AI configuration failed; keeping the last good snapshot (or the options when there is none)")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ai:OpenRouter model settings differ from the managed AI configuration in {Count} feature(s). The managed configuration wins; the settings are seed values only. Differences: {Differences}")]
    private static partial void LogDrift(ILogger logger, int count, string differences);

    /// <summary>One loaded configuration with its resolved routes. A feature missing from the stored routes resolves from the options.</summary>
    private sealed class State(
        AiConfigSnapshot snapshot,
        IReadOnlyDictionary<string, AiRoute> routes,
        bool fromStore,
        OpenRouterOptions fallbackOptions,
        DateTimeOffset loadedAt)
    {
        private readonly Dictionary<string, AiRoute> _fallbackRoutes = new(StringComparer.Ordinal);

        public AiConfigSnapshot Snapshot { get; } = snapshot;

        public bool FromStore { get; } = fromStore;

        public DateTimeOffset LoadedAt { get; } = loadedAt;

        public AiRoute RouteOf(string featureKey)
        {
            if (routes.TryGetValue(featureKey, out var route))
            {
                return route;
            }

            var feature = AiFeatureCatalog.Get(featureKey);
            lock (_fallbackRoutes)
            {
                if (!_fallbackRoutes.TryGetValue(featureKey, out var seeded))
                {
                    seeded = AiConfigSeeder.RouteFor(fallbackOptions, feature) with { AiEnabled = Snapshot.Settings.AiEnabled };
                    _fallbackRoutes[featureKey] = seeded;
                }

                return seeded;
            }
        }
    }
}

/// <summary>
/// An <see cref="IAiRouteProvider"/> that always resolves from the current <c>Ai:OpenRouter</c> options (no store, no cache), exactly
/// like the clients behaved before routing existed. A client constructed without a router (unit tests, tools) uses it.
/// </summary>
public sealed class StaticAiRouteProvider(IOptions<AiOptions> options) : IAiRouteProvider
{
    public ValueTask<AiRoute> GetRouteAsync(string featureKey, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AiConfigSeeder.RouteFor(options.Value.OpenRouter, AiFeatureCatalog.Get(featureKey)));

    public ValueTask<AiRoute> GetRouteAsync(AiTask task, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AiConfigSeeder.RouteFor(options.Value.OpenRouter, AiFeatureCatalog.ForTask(task)));

    public ValueTask<AiRoute> GetBatchRouteAsync(string featureKey, CancellationToken cancellationToken = default)
    {
        if (AiFeatureCatalog.Get(featureKey).Mode != AiExecutionMode.Batch)
        {
            throw new ArgumentException($"'{featureKey}' is not a batch feature.", nameof(featureKey));
        }

        return GetRouteAsync(featureKey, cancellationToken);
    }

    public ValueTask<AiGlobalSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AiConfigSeeder.SettingsOf(options.Value.OpenRouter));

    public void Invalidate()
    {
    }
}
