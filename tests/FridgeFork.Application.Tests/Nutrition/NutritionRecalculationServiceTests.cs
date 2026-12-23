using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary><see cref="NutritionRecalculationService"/>: the shared recalculation loop (plan 5.5).</summary>
public sealed class NutritionRecalculationServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Start = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CalculatedAt_IsTakenBeforeTheInputsAreRead()
    {
        var clock = new StepClock(Start);
        var reader = new FakeInputReader();
        var store = new FakeNutritionStore();
        var id = reader.Add(1);
        // The read "takes" time: a CalculatedAt taken after it would be 5 minutes later than Start.
        reader.Clock = () =>
        {
            var seen = clock.Now.UtcDateTime;
            clock.Advance(TimeSpan.FromMinutes(5));
            return seen;
        };

        var run = await NutritionRecalculationService.RunAsync(
            reader, store, CookingYieldTable.Empty, [id], NutritionTrigger.Mapping, dryRun: false, sink: null, Token, new NutritionRecalculationHooks { Time = clock });

        run.Calculated.ShouldBe(1);
        store.Upserts.ShouldHaveSingleItem().ShouldHaveSingleItem().CalculatedAt.ShouldBe(Start.UtcDateTime);
    }

    [Fact]
    public async Task ARecipeTheCalculatorCannotHandle_IsSkipped_AndItsIdReturned_TheRestIsStored()
    {
        var reader = new FakeInputReader();
        var good1 = reader.Add(1);
        var bad = reader.AddBroken(2);
        var good2 = reader.Add(3);
        var store = new FakeNutritionStore();
        var failed = new List<Guid>();

        var run = await NutritionRecalculationService.RunAsync(
            reader, store, CookingYieldTable.Empty, [good1, bad, good2], NutritionTrigger.Import, false, null, Token,
            new NutritionRecalculationHooks { OnFailed = (id, _) => failed.Add(id) });

        run.Calculated.ShouldBe(2);
        run.Failed.ShouldBe(1);
        run.FailedIds.ShouldBe([bad]);
        failed.ShouldBe([bad]);
        store.Upserts.ShouldHaveSingleItem().Select(w => w.RecipeId).ShouldBe([good1, good2], ignoreOrder: true);
    }

    [Fact]
    public async Task ASinkThatThrowsForOneRecipe_CountsAsAFailure_AndTheBatchGoesOn()
    {
        var reader = new FakeInputReader();
        var a = reader.Add(1);
        var b = reader.Add(2);
        var store = new FakeNutritionStore();
        var sink = new ThrowingSink(b);

        var run = await NutritionRecalculationService.RunAsync(reader, store, CookingYieldTable.Empty, [a, b], NutritionTrigger.Import, false, sink, Token);

        run.Requested.ShouldBe(2);
        run.Calculated.ShouldBe(1);
        run.Failed.ShouldBe(1);
        run.FailedIds.ShouldBe([b]);
        store.Upserts.ShouldHaveSingleItem().ShouldHaveSingleItem().RecipeId.ShouldBe(a);
    }

    [Fact]
    public async Task ADryRun_StoresNothing_AndCallsNoStoredHook()
    {
        var reader = new FakeInputReader();
        var store = new FakeNutritionStore();
        var stored = 0;
        var sink = new CountingSink();

        var run = await NutritionRecalculationService.RunAsync(
            reader, store, CookingYieldTable.Empty, [reader.Add(1), reader.Add(2)], NutritionTrigger.Import, dryRun: true, sink, Token,
            new NutritionRecalculationHooks { OnStored = _ => stored++ });

        run.Calculated.ShouldBe(2);
        store.Upserts.ShouldBeEmpty();
        stored.ShouldBe(0);
        sink.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Recipes_AreReadAndStoredInBatchesOf500()
    {
        var reader = new FakeInputReader();
        var ids = Enumerable.Range(1, 1203).Select(n => reader.Add(n)).ToList();
        var store = new FakeNutritionStore();
        var progress = new List<(int, int)>();

        var run = await NutritionRecalculationService.RunAsync(
            reader, store, CookingYieldTable.Empty, ids, NutritionTrigger.Import, false, null, Token,
            new NutritionRecalculationHooks { OnProgress = (done, total) => progress.Add((done, total)) });

        run.Calculated.ShouldBe(1203);
        reader.BatchSizes.ShouldBe([500, 500, 203]);
        store.Upserts.Select(u => u.Count).ShouldBe([500, 500, 203]);
        progress.ShouldBe([(500, 1203), (1000, 1203), (1203, 1203)]);
    }

    [Fact]
    public async Task DuplicateIds_AreCalculatedOnce_AndMissingOnesCounted()
    {
        var reader = new FakeInputReader();
        var a = reader.Add(1);
        var store = new FakeNutritionStore();

        var run = await NutritionRecalculationService.RunAsync(reader, store, CookingYieldTable.Empty, [a, a, Guid.NewGuid()], NutritionTrigger.Import, false, null, Token);

        run.Calculated.ShouldBe(1);
        run.Missing.ShouldBe(1);
    }

    [Fact]
    public async Task AStoreFailure_ReachesTheCaller()
    {
        var reader = new FakeInputReader();
        var store = new FakeNutritionStore { Throws = _ => true };

        await Should.ThrowAsync<InvalidOperationException>(() => NutritionRecalculationService.RunAsync(
            reader, store, CookingYieldTable.Empty, [reader.Add(1)], NutritionTrigger.Import, false, null, Token));
    }

    [Fact]
    public async Task Cancellation_IsCheckedBetweenBatches()
    {
        var reader = new FakeInputReader();
        var ids = Enumerable.Range(1, 3).Select(n => reader.Add(n)).ToList();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => NutritionRecalculationService.RunAsync(
            reader, new FakeNutritionStore(), CookingYieldTable.Empty, ids, NutritionTrigger.Import, false, null, cts.Token));
    }

    private sealed class ThrowingSink(Guid failFor) : INutritionResultSink
    {
        public void Add(NutritionRecipeInput recipe, NutritionResult result, IReadOnlyDictionary<Guid, NutritionProductInput> products)
        {
            if (recipe.RecipeId == failFor)
            {
                throw new InvalidOperationException("sink failed");
            }
        }
    }

    private sealed class CountingSink : INutritionResultSink
    {
        public int Count { get; private set; }

        public void Add(NutritionRecipeInput recipe, NutritionResult result, IReadOnlyDictionary<Guid, NutritionProductInput> products) => Count++;
    }
}
