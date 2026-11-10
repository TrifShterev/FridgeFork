using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Importer.Pipeline;

/// <summary>What one batch call produced after its results were persisted by the caller.</summary>
internal sealed record BatchOutcome(IReadOnlyCollection<string> OkKeys, IReadOnlyList<AiItemFailure> Failures, AiUsage Usage);

/// <summary>Outcome of one stage run: done this run, permanently rejected, out of attempts, and whether it stopped early.</summary>
internal sealed record StageResult(int Succeeded, int Rejected, int Exhausted, bool Stopped, string? StopReason, AiUsage Usage);

/// <summary>
/// Runs one AI stage over a to-do list with the importer's failure policy:
/// InputRejected is permanent; every other reason is retried in fresh batches, at most <see cref="MaxAttempts"/>
/// attempts per key (counted across runs); an AiClientException (network, quota, budget) stops the stage cleanly so
/// the next run resumes; a FluentValidation ValidationException is a coding bug and propagates.
/// </summary>
internal static class AiStageRunner
{
    public const int MaxAttempts = 3;

    // parallelism: how many batches may be in flight at once (default 1 = one after another). Each batch's result is applied
    // under a lock, so the failure bookkeeping and the totals stay consistent; "call" itself runs concurrently and must be
    // thread-safe (the staging appends are). The first AiClientException stops the stage: the batches still in flight are
    // cancelled and what finished is kept.
    public static async Task<StageResult> RunAsync<T>(
        string stage,
        string? language,
        IReadOnlyList<T> todo,
        Func<T, string> keyOf,
        Func<IReadOnlyList<T>, IReadOnlyList<IReadOnlyList<T>>> plan,
        Func<IReadOnlyList<T>, CancellationToken, Task<BatchOutcome>> call,
        FailureStore failures,
        TextWriter log,
        CancellationToken cancellationToken,
        int parallelism = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        string Unit(string key) => language is null ? key : key + "|" + language;
        var label = language is null ? stage : stage + "/" + language;

        var pending = todo.Where(item => !failures.IsExhausted(stage, Unit(keyOf(item)))).ToList();
        var succeeded = 0;
        var usage = AiUsage.Zero;
        var stopped = false;
        string? stopReason = null;
        var gate = new object();

        for (var round = 1; round <= MaxAttempts && pending.Count > 0 && !stopped; round++)
        {
            var batches = plan(pending);
            var retry = new List<T>?[batches.Count];
            var finished = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            try
            {
                await Parallel.ForEachAsync(
                    Enumerable.Range(0, batches.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = stop.Token },
                    async (index, token) =>
                    {
                        var batch = batches[index];
                        BatchOutcome outcome;
                        try
                        {
                            outcome = await call(batch, token);
                        }
                        catch (AiClientException ex)
                        {
                            lock (gate)
                            {
                                if (!stopped)
                                {
                                    stopReason = ex is AiBudgetExceededException ? "request budget used up" : ex.Message;
                                    stopped = true;
                                    log.WriteLine($"  {label}: stopped ({stopReason}). Stored results are kept; run the stage again to resume.");
                                }
                            }

                            await stop.CancelAsync();
                            return;
                        }

                        lock (gate)
                        {
                            usage += outcome.Usage;
                            var failedByKey = outcome.Failures.GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                            var next = new List<T>();
                            foreach (var item in batch)
                            {
                                var key = keyOf(item);
                                if (outcome.OkKeys.Contains(key))
                                {
                                    succeeded++;
                                    failures.Clear(stage, Unit(key));
                                    continue;
                                }

                                var failure = failedByKey.GetValueOrDefault(key);
                                var permanent = failure?.Reason == AiFailureReason.InputRejected;
                                failures.RecordFailure(
                                    stage,
                                    Unit(key),
                                    (failure?.Reason ?? AiFailureReason.MissingFromOutput).ToString(),
                                    failure?.Detail ?? "No result and no failure reported.",
                                    permanent);
                                if (!permanent && failures.Attempts(stage, Unit(key)) < MaxAttempts)
                                {
                                    next.Add(item);
                                }
                            }

                            retry[index] = next;
                            failures.Save();
                            finished++;
                            log.WriteLine($"  {label}: round {round}, batch {finished}/{batches.Count} done, {outcome.OkKeys.Count}/{batch.Count} ok");
                        }
                    });
            }
            catch (OperationCanceledException) when (stopped && !cancellationToken.IsCancellationRequested)
            {
                // Our own stop signal after a provider error: the batches in flight were cancelled, the finished ones are kept.
            }

            pending = retry.Where(list => list is not null).SelectMany(list => list!).ToList();
        }

        failures.Save();
        var rejected = todo.Count(item => failures.IsPermanent(stage, Unit(keyOf(item))));
        var exhausted = todo.Count(item => failures.IsExhausted(stage, Unit(keyOf(item)))) - rejected;
        return new StageResult(succeeded, rejected, exhausted, stopped, stopReason, usage);
    }
}
