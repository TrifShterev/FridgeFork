using System.Threading.Channels;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.Nutrition;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary><c>NutritionRecalcWorker</c> (T1.3): it waits for a signal instead of polling. No database, no real waiting.</summary>
[Trait("DbGroup", "NonDb")]
public sealed class NutritionRecalcWorkerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Hands every requested delay to the test, which lets it elapse by hand.</summary>
    private sealed class ManualTimers : TimeProvider
    {
        public Channel<(TimeSpan Due, Action Elapse)> Delays { get; } = Channel.CreateUnbounded<(TimeSpan, Action)>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Writer.TryWrite((dueTime, () => callback(state)));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class QueueStore : IRecipeNutritionStore
    {
        public Channel<int> Reads { get; } = Channel.CreateUnbounded<int>();

        public Func<Task<IReadOnlyList<Guid>>> Read { get; set; } = () => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken)
        {
            Reads.Writer.TryWrite(take);
            return Read();
        }

        public Task UpsertAsync(IReadOnlyList<RecipeNutritionWrite> writes, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);
        public Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class NoReader : INutritionInputReader
    {
        public Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the queue of these tests is empty");
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly BackgroundService _worker;

        public Rig(bool enabled = true)
        {
            var options = new NutritionOptions { RecalcEnabled = enabled };
            var index = new CatalogueIndex(TimeProvider.System);
            index.Load(GuestCatalogue.Snapshot());
            var services = new ServiceCollection();
            services.AddSingleton<IRecipeNutritionStore>(Store);
            services.AddScoped<INutritionInputReader, NoReader>();
            services.AddScoped(p => new NutritionRecalculator(
                p.GetRequiredService<INutritionInputReader>(), Store, CookingYieldTable.Empty, index, Time,
                NullLogger<NutritionRecalculator>.Instance));
            _services = services.BuildServiceProvider();
            var queue = new NutritionRecalcQueue(options, Time, NullLogger<NutritionRecalcQueue>.Instance);
            var drain = new NutritionRecalcDrain(_services.GetRequiredService<IServiceScopeFactory>(), queue, Time);
            _worker = new NutritionRecalcWorker(
                _services.GetRequiredService<IServiceProviderIsService>(), options, Signal, drain, index, Time,
                NullLogger<NutritionRecalcWorker>.Instance);
        }

        public QueueStore Store { get; } = new();

        public ManualTimers Time { get; } = new();

        public NutritionRecalcSignal Signal { get; } = new();

        public Task StartAsync() => _worker.StartAsync(Token);

        public Task NextReadAsync() => Store.Reads.Reader.ReadAsync(Token).AsTask().WaitAsync(Patience, Token);

        public async Task StopAsync() => await _worker.StopAsync(Token);

        public async ValueTask DisposeAsync()
        {
            await _worker.StopAsync(CancellationToken.None);
            _worker.Dispose();
            await _services.DisposeAsync();
        }
    }

    [Fact]
    public async Task WithoutASignal_TheQueueIsNeverRead()
    {
        await using var rig = new Rig();

        await rig.StartAsync();
        await rig.StopAsync();

        rig.Store.Reads.Reader.TryRead(out _).ShouldBeFalse();
        rig.Time.Delays.Reader.TryRead(out _).ShouldBeFalse("nothing waits on a timer");
    }

    [Fact]
    public async Task ASignalDuringADrain_CausesOneMoreDrain()
    {
        await using var rig = new Rig();
        var gate = new TaskCompletionSource<IReadOnlyList<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Store.Read = () => gate.Task;
        await rig.StartAsync();

        rig.Signal.Set();
        await rig.NextReadAsync();
        rig.Signal.Set();
        rig.Signal.Set();
        gate.SetResult([]);

        await rig.NextReadAsync();
        await rig.StopAsync();
        rig.Store.Reads.Reader.TryRead(out _).ShouldBeFalse("two signals during one drain are one more drain");
    }

    [Fact]
    public async Task AFailingDrain_IsRetriedFiveTimes_ThenWaitsForTheNextSignal()
    {
        await using var rig = new Rig();
        rig.Store.Read = () => throw new InvalidOperationException("database down");
        await rig.StartAsync();

        rig.Signal.Set();
        await rig.NextReadAsync();
        var delays = new List<double>();
        for (var retry = 0; retry < 5; retry++)
        {
            var (due, elapse) = await rig.Time.Delays.Reader.ReadAsync(Token).AsTask().WaitAsync(Patience, Token);
            delays.Add(due.TotalSeconds);
            elapse();
            await rig.NextReadAsync();
        }

        delays.ShouldBe([30, 60, 120, 240, 480]);

        // It gave up: the next read comes only with the next signal.
        rig.Signal.Set();
        await rig.NextReadAsync();
        var next = await rig.Time.Delays.Reader.ReadAsync(Token).AsTask().WaitAsync(Patience, Token);
        next.Due.TotalSeconds.ShouldBe(30);
    }

    [Fact]
    public async Task RecalcDisabled_IgnoresSignals()
    {
        await using var rig = new Rig(enabled: false);
        rig.Signal.Set();

        await rig.StartAsync();
        await rig.StopAsync();

        rig.Store.Reads.Reader.TryRead(out _).ShouldBeFalse();
    }
}
