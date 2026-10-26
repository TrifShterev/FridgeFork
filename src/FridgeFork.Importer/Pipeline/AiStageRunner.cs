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

    public static async Task<StageResult> RunAsync<T>(
        string stage,
        string? language,
        IReadOnlyList<T> todo,
        Func<T, string> keyOf,
        Func<IReadOnlyList<T>, IReadOnlyList<IReadOnlyList<T>>> plan,
        Func<IReadOnlyList<T>, CancellationToken, Task<BatchOutcome>> call,
        FailureStore failures,
        TextWriter log,
        CancellationToken cancellationToken)
    {
        string Unit(string key) => language is null ? key : key + "|" + language;
        var label = language is null ? stage : stage + "/" + language;

        var pending = todo.Where(item => !failures.IsExhausted(stage, Unit(keyOf(item)))).ToList();
        var succeeded = 0;
        var usage = AiUsage.Zero;
        var stopped = false;
        string? stopReason = null;

        for (var round = 1; round <= MaxAttempts && pending.Count > 0 && !stopped; round++)
        {
            var next = new List<T>();
            var batches = plan(pending);
            var batchNumber = 0;
            foreach (var batch in batches)
            {
                batchNumber++;
                BatchOutcome outcome;
                try
                {
                    outcome = await call(batch, cancellationToken);
                }
                catch (AiClientException ex)
                {
                    stopReason = ex is AiBudgetExceededException ? "request budget used up" : ex.Message;
                    stopped = true;
                    await log.WriteLineAsync($"  {label}: stopped ({stopReason}). Stored results are kept; run the stage again to resume.");
                    break;
                }

                usage += outcome.Usage;
                var failedByKey = outcome.Failures.GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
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

                failures.Save();
                await log.WriteLineAsync($"  {label}: round {round}, batch {batchNumber}/{batches.Count}, {outcome.OkKeys.Count}/{batch.Count} ok");
            }

            pending = next;
        }

        failures.Save();
        var rejected = todo.Count(item => failures.IsPermanent(stage, Unit(keyOf(item))));
        var exhausted = todo.Count(item => failures.IsExhausted(stage, Unit(keyOf(item)))) - rejected;
        return new StageResult(succeeded, rejected, exhausted, stopped, stopReason, usage);
    }
}
