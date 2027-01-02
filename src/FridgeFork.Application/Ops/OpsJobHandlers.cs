using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Application.Billing;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Nutrition;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Application.Ops;

/// <summary>
/// Use case: the billing job (<c>POST /ops/jobs/billing</c>, hourly). Ops key only. Runs each step once, in this order, a
/// failing step never stopping the next:
/// <list type="number">
/// <item><c>prepaid-start</c> (<see cref="StartDuePrepaidHandler"/>): paid prepaid years whose start has come become Active
/// (the access itself does not wait for this, see <see cref="PrepaidYears"/>);</item>
/// <item><c>prepaid-end</c> (<see cref="EndExpiredPrepaidHandler"/>): prepaid years that are over become Ended;</item>
/// <item><c>confirmations</c> (<see cref="ResendConfirmationsHandler"/>): contract confirmations that never went out;</item>
/// <item><c>prepaid-trial-pay-links</c> (<see cref="SendPrepaidTrialPayLinksHandler"/>): reminders with the pay link on trial days 4 and 6, while
/// the year is unpaid (the link itself is in the contract confirmation);</item>
/// <item><c>prepaid-trial-end</c> (<see cref="EndExpiredPrepaidTrialsHandler"/>): unpaid prepaid trials that are over;</item>
/// <item><c>deleted-account-renewals</c> (<see cref="StopDeletedAccountRenewalsHandler"/>): subscriptions that still renew although
/// their account is deleted;</item>
/// <item><c>renewal-reminders</c> (<see cref="SendPrepaidRenewalRemindersHandler"/>): 14 and 3 days before a year ends.</item>
/// </list>
/// Steps 1 to 6 need <c>Billing:Jobs:Enabled</c>, step 7 <c>Billing:RenewalReminders:Enabled</c>. Each takes at most
/// <c>Billing:Jobs:BatchSize</c> rows per call; a full batch reports <c>moreRemains</c>.
/// </summary>
public sealed class RunBillingJobHandler(OpsJobRunner runner, BillingOptions options)
{
    public Task<OpsJobResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var steps = new List<OpsJobStep>();
        if (options.Jobs.Enabled)
        {
            steps.Add(Step<StartDuePrepaidHandler>("prepaid-start", (h, ct) => h.HandleAsync(ct)));
            steps.Add(Step<EndExpiredPrepaidHandler>("prepaid-end", (h, ct) => h.HandleAsync(ct)));
            steps.Add(Step<ResendConfirmationsHandler>("confirmations", (h, ct) => h.HandleAsync(ct)));
            steps.Add(Step<SendPrepaidTrialPayLinksHandler>("prepaid-trial-pay-links", (h, ct) => h.HandleAsync(ct)));
            steps.Add(Step<EndExpiredPrepaidTrialsHandler>("prepaid-trial-end", (h, ct) => h.HandleAsync(ct)));
            steps.Add(Step<StopDeletedAccountRenewalsHandler>("deleted-account-renewals", (h, ct) => h.HandleAsync(ct)));
        }

        if (options.RenewalReminders.Enabled)
        {
            steps.Add(Step<SendPrepaidRenewalRemindersHandler>("renewal-reminders", (h, ct) => h.HandleAsync(ct)));
        }

        return runner.RunAsync(OpsJobNames.Billing, steps, cancellationToken);
    }

    private OpsJobStep Step<THandler>(string name, Func<THandler, CancellationToken, Task<BillingJobResult>> run)
        where THandler : notnull =>
        new(name, async (services, ct) =>
        {
            var result = await run(services.GetRequiredService<THandler>(), ct);
            return new OpsJobStepResult(
                result.Processed, result.Failed, result.Processed + result.Failed >= Math.Clamp(options.Jobs.BatchSize, 1, 1000));
        });
}

/// <summary>
/// Use case: the scan-history retention job (<c>POST /ops/jobs/scan-retention</c>, daily). Ops key only. One step,
/// <c>scan-history</c> (<see cref="PurgeScanHistoryHandler"/>): deletes scans older than
/// <c>SnapFridge:HistoryRetentionDays</c> and old spin-ledger rows, in committed batches; <c>processed</c> counts the scans.
/// </summary>
public sealed class RunScanRetentionJobHandler(OpsJobRunner runner)
{
    public Task<OpsJobResponse> HandleAsync(CancellationToken cancellationToken) =>
        runner.RunAsync(
            OpsJobNames.ScanRetention,
            [
                new OpsJobStep("scan-history", async (services, ct) =>
                    new OpsJobStepResult(await services.GetRequiredService<PurgeScanHistoryHandler>().HandleAsync(ct), 0, false)),
            ],
            cancellationToken);
}

/// <summary>
/// Use case: the AI call-log retention job (<c>POST /ops/jobs/ai-log-retention</c>, daily). Ops key only. One step,
/// <c>ai-call-logs</c> (<see cref="PurgeAiCallLogsHandler"/>): deletes log rows older than 400 days, at most
/// <see cref="PurgeAiCallLogsHandler.MaxRowsPerRun"/> per call.
/// </summary>
public sealed class RunAiLogRetentionJobHandler(OpsJobRunner runner)
{
    public Task<OpsJobResponse> HandleAsync(CancellationToken cancellationToken) =>
        runner.RunAsync(
            OpsJobNames.AiLogRetention,
            [
                new OpsJobStep("ai-call-logs", async (services, ct) =>
                {
                    var deleted = await services.GetRequiredService<PurgeAiCallLogsHandler>().HandleAsync(ct) ?? 0;
                    return new OpsJobStepResult(deleted, 0, deleted >= PurgeAiCallLogsHandler.MaxRowsPerRun);
                }),
            ],
            cancellationToken);
}

/// <summary>
/// Use case: the daily nutrition recalculation (<c>POST /ops/jobs/nutrition-recalc</c>). Ops key only. The safety net behind
/// the in-process signal: it empties the same queue (<see cref="NutritionRecalcDrain"/>: stale rows, rows of an older
/// calculator version, recipes without a row), so it catches what another process queued (the importer) and what failed
/// before. One step, <c>nutrition</c>; <c>failed</c> counts recipes whose calculation threw. Off with
/// <c>Nutrition:RecalcEnabled = false</c>, like the in-process worker.
/// </summary>
public sealed class RunNutritionRecalcJobHandler(
    OpsJobRunner runner,
    NutritionRecalcDrain drain,
    NutritionOptions options,
    IRecipeNutritionStore? store = null)
{
    /// <summary>The drain stops itself before the runner's budget, so its counts are never lost.</summary>
    private static readonly TimeSpan DrainBudget = OpsJobRunner.Budget - TimeSpan.FromSeconds(30);

    public Task<OpsJobResponse> HandleAsync(CancellationToken cancellationToken) =>
        runner.RunAsync(
            OpsJobNames.NutritionRecalc,
            !options.RecalcEnabled || store is null
                ? []
                :
                [
                    new OpsJobStep("nutrition", async (_, ct) =>
                    {
                        var result = await drain.DrainAsync(DrainBudget, ct);
                        return result.GaveUp
                            ? throw new InvalidOperationException(
                                $"Nutrition recalculation gave up after {NutritionRecalcDrain.MaxBatchFailures} failed batches in a row ({result.Calculated} recipes were calculated).")
                            : new OpsJobStepResult(result.Calculated, result.Failed, result.MoreRemains);
                    }),
                ],
            cancellationToken);
}
