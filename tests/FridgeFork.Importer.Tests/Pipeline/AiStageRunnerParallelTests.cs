using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>
/// The stage runner with more than one batch in flight: results are applied under one lock, so the failure records,
/// the usage total and the budget stop stay consistent. Deterministic: concurrency is proven with a barrier, and the
/// budget stop waits for the other batch to finish first.
/// </summary>
public sealed class AiStageRunnerParallelTests : IDisposable
{
    private const string Stage = "translate-recipes";

    private readonly TempDirectory _dir = new();
    private readonly StringWriter _log = new();

    public void Dispose() => _dir.Dispose();

    private FailureStore Failures() => new(_dir.File("failures.jsonl"));

    private static AiUsage Usage => new(1, 10, 10);

    private static BatchOutcome Ok(string key) => new(new HashSet<string> { key }, [], Usage);

    private static BatchOutcome Failed(AiFailureReason reason, string key) =>
        new(new HashSet<string>(), [new AiItemFailure(key, null, reason, "scripted")], Usage);

    private Task<StageResult> RunAsync(
        IReadOnlyList<string> todo,
        FailureStore failures,
        Func<IReadOnlyList<string>, Task<BatchOutcome>> script,
        int parallelism)
    {
        var calls = 0;
        return AiStageRunner.RunAsync(
            Stage,
            null,
            todo,
            k => k,
            pending => pending.Select(k => (IReadOnlyList<string>)new[] { k }).ToList(),
            (batch, _) =>
            {
                Interlocked.Increment(ref calls);
                return script(batch);
            },
            failures,
            _log,
            CancellationToken.None,
            parallelism);
    }

    [Fact]
    public async Task ParallelBatches_MixOkAndFailedResults_AreAllRecordedConsistently()
    {
        var failures = Failures();
        var started = new TaskCompletionSource();
        var inFlight = 0;

        var result = await RunAsync(["a", "b", "c", "d", "e", "f"], failures, async batch =>
        {
            // The first three batches must be in flight together: a sequential runner would time out here.
            if (Interlocked.Increment(ref inFlight) == 3)
            {
                started.TrySetResult();
            }

            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            return batch[0] switch
            {
                "b" or "d" => Failed(AiFailureReason.Truncated, batch[0]),   // retryable: retried until attempts run out
                "f" => Failed(AiFailureReason.InputRejected, batch[0]),      // permanent: never retried
                _ => Ok(batch[0]),
            };
        }, parallelism: 3);

        result.Succeeded.ShouldBe(3);
        result.Rejected.ShouldBe(1);
        result.Exhausted.ShouldBe(2);
        result.Stopped.ShouldBeFalse();
        // Round 1: six batches. Rounds 2 and 3: only b and d (f is permanent). Ten calls in all, none lost.
        result.Usage.Calls.ShouldBe(10);
        failures.Attempts(Stage, "b").ShouldBe(3);
        failures.Attempts(Stage, "d").ShouldBe(3);
        failures.Get(Stage, "a").ShouldBeNull();
        failures.IsPermanent(Stage, "f").ShouldBeTrue();
    }

    [Fact]
    public async Task ParallelBatches_BudgetStop_KeepsTheBatchesThatFinished()
    {
        var failures = Failures();
        var firstFinished = new TaskCompletionSource();

        var result = await RunAsync(["a", "b"], failures, async batch =>
        {
            if (batch[0] == "a")
            {
                firstFinished.TrySetResult();
                return Ok("a");
            }

            // "b" is in flight with "a"; it runs out of budget only after "a" has finished, so "a" must be kept.
            await firstFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            throw new AiBudgetExceededException("cap");
        }, parallelism: 2);

        result.Stopped.ShouldBeTrue();
        result.StopReason.ShouldBe("request budget used up");
        result.Succeeded.ShouldBe(1);
        failures.Get(Stage, "a").ShouldBeNull();
        failures.Get(Stage, "b").ShouldBeNull(); // the budget stop is not a failure of the item
        Failures().Attempts(Stage, "b").ShouldBe(0);
    }

    [Fact]
    public async Task ParallelBatches_AProviderError_StopsTheStage_ButKeepsFinishedRetryableFailures()
    {
        var failures = Failures();
        var firstFinished = new TaskCompletionSource();

        var result = await RunAsync(["a", "b"], failures, async batch =>
        {
            if (batch[0] == "a")
            {
                firstFinished.TrySetResult();
                return Failed(AiFailureReason.Unparseable, "a");
            }

            await firstFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            throw new AiClientException("provider down");
        }, parallelism: 2);

        result.Stopped.ShouldBeTrue();
        result.StopReason.ShouldBe("provider down");
        failures.Attempts(Stage, "a").ShouldBe(1);
        Failures().Attempts(Stage, "a").ShouldBe(1);
    }
}
