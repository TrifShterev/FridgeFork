using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary><see cref="NutritionRecalcQueue"/>: per-recipe back-off, batch halving and the deferred ids (plan 5.5).</summary>
public sealed class NutritionRecalcQueueTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Start = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public Rig(int batch = 8, int intervalSeconds = 10, int maxBackoffMinutes = 60)
        {
            Clock = new StepClock(Start);
            Options = new NutritionOptions { RecalcBatchSize = batch, RecalcIntervalSeconds = intervalSeconds, RecalcMaxBackoffMinutes = maxBackoffMinutes };
            Queue = new NutritionRecalcQueue(Options, Clock, NullLogger<NutritionRecalcQueue>.Instance);
            Recalculator = new NutritionRecalculator(Reader, Store, CookingYieldTable.Empty, new CatalogueIndex(TimeProvider.System), Clock, NullLogger<NutritionRecalculator>.Instance);
        }

        public StepClock Clock { get; }

        public NutritionOptions Options { get; }

        public FakeInputReader Reader { get; } = new();

        public FakeNutritionStore Store { get; } = new();

        public NutritionRecalcQueue Queue { get; }

        public NutritionRecalculator Recalculator { get; }

        public Task<NutritionQueueTick> TickAsync() => Queue.RunOnceAsync(Store, Recalculator, Token);
    }

    [Fact]
    public async Task ANormalTick_CalculatesTheQueue_AndKeepsTheBatchSize()
    {
        var rig = new Rig();
        rig.Store.Queue = [rig.Reader.Add(1), rig.Reader.Add(2)];

        var tick = await rig.TickAsync();

        tick.ShouldBe(new NutritionQueueTick(2, 0, 2, 0, 0, false));
        tick.DidWork.ShouldBeTrue();
        rig.Queue.CurrentBatchSize.ShouldBe(8);
    }

    [Fact]
    public async Task AnEmptyQueue_DoesNoWork()
    {
        var rig = new Rig();

        var tick = await rig.TickAsync();

        tick.DidWork.ShouldBeFalse();
        rig.Reader.BatchSizes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailingRecipe_BacksOffForOneInterval_ThenDoubles_AndRecoveryClearsIt()
    {
        var rig = new Rig();
        var good = rig.Reader.Add(1);
        var bad = rig.Reader.AddBroken(2);
        rig.Store.Queue = [good, bad];

        var first = await rig.TickAsync();
        first.Calculated.ShouldBe(1);
        first.Failed.ShouldBe(1);
        rig.Queue.BackingOff.ShouldBe(1);

        // Inside the 10 s wait the bad one is deferred.
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        var second = await rig.TickAsync();
        second.Deferred.ShouldBe(1);
        second.Calculated.ShouldBe(1);
        second.Failed.ShouldBe(0);

        // After it: tried again, fails, waits 20 s.
        rig.Clock.Advance(TimeSpan.FromSeconds(6));
        (await rig.TickAsync()).Failed.ShouldBe(1);
        rig.Clock.Advance(TimeSpan.FromSeconds(15));
        (await rig.TickAsync()).Deferred.ShouldBe(1);
        rig.Clock.Advance(TimeSpan.FromSeconds(6));
        (await rig.TickAsync()).Failed.ShouldBe(1);

        // The recipe is fixed: its next try succeeds and clears the back-off.
        rig.Reader.Add(2);
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        var recovered = await rig.TickAsync();
        recovered.Failed.ShouldBe(0);
        recovered.Calculated.ShouldBe(2);
        rig.Queue.BackingOff.ShouldBe(0);
    }

    [Fact]
    public async Task TheBackoff_IsCappedAtTheMaximum()
    {
        var rig = new Rig(intervalSeconds: 60, maxBackoffMinutes: 2);
        rig.Store.Queue = [rig.Reader.AddBroken(1)];

        for (var i = 0; i < 6; i++)
        {
            await rig.TickAsync();
            rig.Clock.Advance(TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(1)));
        }

        // Every wait was at most 2 minutes, so the recipe was tried on each pass (never deferred).
        (await rig.TickAsync()).Failed.ShouldBe(1);
    }

    [Fact]
    public async Task TheBatch_HalvesAfterAStoreException_AndDoublesBackOnSuccess()
    {
        var rig = new Rig(batch: 8);
        var ids = Enumerable.Range(1, 8).Select(n => rig.Reader.Add(n)).ToList();
        rig.Store.Queue = ids;
        var fail = true;
        rig.Store.Throws = _ => fail;

        var first = await rig.TickAsync();
        first.BatchFailed.ShouldBeTrue();
        first.DidWork.ShouldBeTrue();
        rig.Queue.CurrentBatchSize.ShouldBe(4);

        (await rig.TickAsync()).BatchFailed.ShouldBeTrue();
        rig.Queue.CurrentBatchSize.ShouldBe(2);
        (await rig.TickAsync()).BatchFailed.ShouldBeTrue();
        rig.Queue.CurrentBatchSize.ShouldBe(1);

        // A single recipe that still fails backs off.
        (await rig.TickAsync()).BatchFailed.ShouldBeTrue();
        rig.Queue.CurrentBatchSize.ShouldBe(1);
        rig.Queue.BackingOff.ShouldBe(1);

        fail = false;
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        (await rig.TickAsync()).Calculated.ShouldBe(1);
        rig.Queue.CurrentBatchSize.ShouldBe(2);
        await rig.TickAsync();
        rig.Queue.CurrentBatchSize.ShouldBe(4);
        await rig.TickAsync();
        rig.Queue.CurrentBatchSize.ShouldBe(8);
        await rig.TickAsync();
        rig.Queue.CurrentBatchSize.ShouldBe(8); // never above the configured size
    }

    [Fact]
    public async Task TheQueueRead_AsksForExtraIds_ToStepOverTheWaitingOnes()
    {
        var rig = new Rig(batch: 2);
        var bad = rig.Reader.AddBroken(1);
        var good1 = rig.Reader.Add(2);
        var good2 = rig.Reader.Add(3);
        rig.Store.Queue = [bad, good1, good2];
        await rig.TickAsync(); // bad is now backing off

        var tick = await rig.TickAsync();

        rig.Store.QueueTakes.ShouldBe([2, 3]);
        tick.Deferred.ShouldBe(1);
    }

    [Fact]
    public async Task AFullQueueOfWaitingRecipes_DoesNoWork()
    {
        var rig = new Rig(batch: 1);
        rig.Store.Queue = [rig.Reader.AddBroken(1)];
        await rig.TickAsync();

        var tick = await rig.TickAsync();

        tick.DidWork.ShouldBeFalse();
        tick.Deferred.ShouldBe(1);
    }

    [Fact]
    public async Task AFailingQueueRead_ThrowsToTheCaller()
    {
        var rig = new Rig();
        var queue = new NutritionRecalcQueue(rig.Options, rig.Clock, NullLogger<NutritionRecalcQueue>.Instance);

        await Should.ThrowAsync<InvalidOperationException>(() => queue.RunOnceAsync(new ThrowingQueueStore(), rig.Recalculator, Token));
    }

    private sealed class ThrowingQueueStore : FridgeFork.Application.Abstractions.Nutrition.IRecipeNutritionStore
    {
        public Task UpsertAsync(IReadOnlyList<FridgeFork.Application.Abstractions.Nutrition.RecipeNutritionWrite> writes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("queue read failed");
    }
}
