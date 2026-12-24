using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Ops;

/// <summary>Problem codes of the job endpoints (<c>/ops/jobs/*</c>).</summary>
public static class OpsProblemCodes
{
    /// <summary>409: the same job is still running; nothing was started.</summary>
    public const string JobAlreadyRunning = "job-already-running";

    /// <summary>500: at least one step failed; <c>steps</c> tells which.</summary>
    public const string JobFailed = "job-failed";
}

/// <summary>The job names, as in the URLs.</summary>
public static class OpsJobNames
{
    public const string Billing = "billing";
    public const string ScanRetention = "scan-retention";
    public const string AiLogRetention = "ai-log-retention";
    public const string NutritionRecalc = "nutrition-recalc";
}

/// <summary>How one step of a job ended.</summary>
public enum OpsJobStepStatus
{
    /// <summary>It ran to its end. Rows that failed on their own are counted in <c>failed</c>.</summary>
    Done = 0,

    /// <summary>It threw. What it saved before that stays saved.</summary>
    Failed = 1,

    /// <summary>The time budget ended it, or it never started. The next call continues; its counts may be too low.</summary>
    OutOfTime = 2,
}

/// <summary>One step of a job.</summary>
/// <param name="Step">The step's name.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Processed">Rows done (deleted, started, sent, calculated).</param>
/// <param name="Failed">Rows that failed; the next run tries them again.</param>
public sealed record OpsJobStepDto(string Step, OpsJobStepStatus Status, int Processed, int Failed);

/// <summary>What one run of a job did.</summary>
/// <param name="Job">The job, as in the URL.</param>
/// <param name="Enabled">False when configuration switches the whole job off: nothing ran.</param>
/// <param name="MoreRemains">
/// More work is probably waiting (a full batch, or the time budget ended the run): call the job again now, or leave it to the
/// next scheduled call.
/// </param>
/// <param name="ElapsedMs">How long it took.</param>
/// <param name="Steps">The steps that are switched on, in order.</param>
public sealed record OpsJobResponse(string Job, bool Enabled, bool MoreRemains, long ElapsedMs, IReadOnlyList<OpsJobStepDto> Steps)
{
    /// <summary>True when no step threw and no row failed.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Succeeded => Steps.All(s => s.Status != OpsJobStepStatus.Failed && s.Failed == 0);
}

/// <summary>What a step reports.</summary>
/// <param name="Processed">Rows done.</param>
/// <param name="Failed">Rows that failed.</param>
/// <param name="MoreRemains">More rows are probably waiting.</param>
internal readonly record struct OpsJobStepResult(int Processed, int Failed, bool MoreRemains);

/// <summary>One step: its name and what it runs, in a scope of its own.</summary>
internal sealed record OpsJobStep(string Name, Func<IServiceProvider, CancellationToken, Task<OpsJobStepResult>> RunAsync);

/// <summary>
/// Which jobs are running in this process, so two overlapping calls of one job cannot run it twice at once. Singleton. The API
/// runs as one replica; while a deployment briefly runs two, the steps themselves are safe to repeat (each re-reads its rows).
/// </summary>
public sealed class OpsJobLocks
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);

    /// <summary>Takes <paramref name="job"/> without waiting; null when it is running. Dispose the result to release it.</summary>
    public IDisposable? TryEnter(string job)
    {
        ArgumentException.ThrowIfNullOrEmpty(job);
        lock (_lock)
        {
            return _running.Add(job) ? new Lease(this, job) : null;
        }
    }

    private void Exit(string job)
    {
        lock (_lock)
        {
            _running.Remove(job);
        }
    }

    private sealed class Lease(OpsJobLocks owner, string job) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Exit(job);
            }
        }
    }
}

/// <summary>
/// Runs a scheduled job for an external scheduler (no in-process timer: the database can sleep between calls). Shared by the
/// job handlers:
/// <list type="bullet">
/// <item><b>Ops key only.</b> The caller must present the valid <c>X-Ops-Key</c>; an admin's token is not enough.</item>
/// <item><b>One run at a time per job:</b> a second call gets 409 <c>job-already-running</c> at once.</item>
/// <item><b>Steps are independent:</b> each has its own scope; a step that throws is logged and reported, and the next still
/// runs.</item>
/// <item><b>Bounded time:</b> after <see cref="Budget"/> the running step is cancelled between statements (committed work
/// stays) and the rest is reported as out of time with <c>moreRemains</c>, well before the ingress time-out (about 4
/// minutes).</item>
/// </list>
/// Scoped.
/// </summary>
public sealed partial class OpsJobRunner(
    IServiceScopeFactory scopes,
    OpsJobLocks locks,
    ICurrentUser caller,
    TimeProvider timeProvider,
    ILogger<OpsJobRunner> logger)
{
    /// <summary>The longest a job runs.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMinutes(3);

    internal async Task<OpsJobResponse> RunAsync(string job, IReadOnlyList<OpsJobStep> steps, CancellationToken cancellationToken)
    {
        // Defence in depth behind the endpoint policy (AGENTS.md rule 5).
        if (!caller.HasOpsKey)
        {
            throw new AccessDeniedException(caller.UserId is not null);
        }

        if (steps.Count == 0)
        {
            return new OpsJobResponse(job, Enabled: false, MoreRemains: false, 0, []);
        }

        using var lease = locks.TryEnter(job)
            ?? throw new StateConflictException(OpsProblemCodes.JobAlreadyRunning, $"The {job} job is already running.");
        var started = timeProvider.GetTimestamp();
        using var budget = new CancellationTokenSource(Budget, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

        var results = new List<OpsJobStepDto>(steps.Count);
        var moreRemains = false;
        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested)
            {
                results.Add(new OpsJobStepDto(step.Name, OpsJobStepStatus.OutOfTime, 0, 0));
                moreRemains = true;
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await step.RunAsync(scope.ServiceProvider, linked.Token);
                results.Add(new OpsJobStepDto(step.Name, OpsJobStepStatus.Done, result.Processed, result.Failed));
                moreRemains |= result.MoreRemains;
                if (result.Processed > 0 || result.Failed > 0)
                {
                    LogStep(logger, job, step.Name, result.Processed, result.Failed);
                }
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (budget.IsCancellationRequested)
            {
                // SqlClient may report the cancelled command as a SqlException, so any error after the budget counts as this.
                LogOutOfTime(logger, ex, job, step.Name);
                results.Add(new OpsJobStepDto(step.Name, OpsJobStepStatus.OutOfTime, 0, 0));
                moreRemains = true;
            }
#pragma warning disable CA1031 // One failing step must not stop the others; it is logged and reported to the caller.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogStepFailed(logger, ex, job, step.Name);
                results.Add(new OpsJobStepDto(step.Name, OpsJobStepStatus.Failed, 0, 0));
            }
        }

        return new OpsJobResponse(job, Enabled: true, moreRemains, (long)timeProvider.GetElapsedTime(started).TotalMilliseconds, results);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {Job}, step {Step}: {Processed} done, {Failed} failed")]
    private static partial void LogStep(ILogger logger, string job, string step, int processed, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job}, step {Step} ran out of time; the next call continues")]
    private static partial void LogOutOfTime(ILogger logger, Exception exception, string job, string step);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}, step {Step} failed; the next call tries again")]
    private static partial void LogStepFailed(ILogger logger, Exception exception, string job, string step);
}
