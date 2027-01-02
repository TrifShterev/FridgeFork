using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Ops;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The scheduled jobs (<c>/api/v1/ops/jobs/*</c>), called by an external scheduler with the <c>X-Ops-Key</c> header. No
/// worker polls the database, so it can sleep between the calls. Not behind the launch switch and without a rate-limit
/// policy: the key is the gate, and a job runs once at a time.
/// </summary>
internal static class OpsEndpoints
{
    private const string Common =
        " Ops key only (`X-Ops-Key`): 401 without a valid key, 403 when a signed-in user (also an Admin) calls without it. " +
        "200 when every step ran and no row failed. 409 with `code` = `job-already-running` when the same job is still running " +
        "(nothing was started). 500 with `code` = `job-failed` and `job`, `moreRemains`, `elapsedMs`, `steps` when a step " +
        "failed or rows failed: the other steps still ran, and the next call tries again. A run stops itself after about 3 " +
        "minutes (`steps[].status` = `outOfTime`); `moreRemains` = true asks for another call. `enabled` = false: the job " +
        "is switched off in configuration and did nothing.";

    public static RouteGroupBuilder MapOps(this RouteGroupBuilder v1)
    {
        var jobs = v1.MapGroup("/ops/jobs").WithTags("Ops").RequireAuthorization(AuthPolicies.OpsKey)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        jobs.MapPost("/billing", async Task<Results<Ok<OpsJobResponse>, ProblemHttpResult>> (
                RunBillingJobHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                Result(context, await handler.HandleAsync(cancellationToken)))
            .WithName("RunBillingJob")
            .WithSummary("Run the billing job once (hourly)")
            .WithDescription(
                "Steps: `prepaid-start`, `prepaid-end`, `confirmations`, `prepaid-trial-pay-links` (reminders for trials that are not " +
                "paid yet; the link itself is in the contract confirmation), `prepaid-trial-end`, `deleted-account-renewals` " +
                "(stops subscriptions that still renew although their account is deleted) " +
                "(`Billing:Jobs:Enabled`) and `renewal-reminders` (`Billing:RenewalReminders:Enabled`)." + Common);

        jobs.MapPost("/scan-retention", async Task<Results<Ok<OpsJobResponse>, ProblemHttpResult>> (
                RunScanRetentionJobHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                Result(context, await handler.HandleAsync(cancellationToken)))
            .WithName("RunScanRetentionJob")
            .WithSummary("Delete old fridge-scan history (daily)")
            .WithDescription(
                "Step `scan-history`: deletes scans older than `SnapFridge:HistoryRetentionDays` and old spin records. " +
                "`processed` counts the scans." + Common);

        jobs.MapPost("/ai-log-retention", async Task<Results<Ok<OpsJobResponse>, ProblemHttpResult>> (
                RunAiLogRetentionJobHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                Result(context, await handler.HandleAsync(cancellationToken)))
            .WithName("RunAiLogRetentionJob")
            .WithSummary("Delete old AI call-log rows (daily)")
            .WithDescription("Step `ai-call-logs`: deletes rows older than 400 days, at most 500,000 per call." + Common);

        jobs.MapPost("/nutrition-recalc", async Task<Results<Ok<OpsJobResponse>, ProblemHttpResult>> (
                RunNutritionRecalcJobHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                Result(context, await handler.HandleAsync(cancellationToken)))
            .WithName("RunNutritionRecalcJob")
            .WithSummary("Recalculate queued recipe nutrition (daily)")
            .WithDescription(
                "Step `nutrition`: empties the recalculation queue (stale recipes, older calculator versions, recipes without " +
                "values). The API does this itself after each change; this call also covers changes made by the importer. Off " +
                "with `Nutrition:RecalcEnabled` = false." + Common);

        return v1;
    }

    /// <summary>200, or 500 <c>job-failed</c> with the same fields, so the scheduler can alert on the status alone.</summary>
    private static Results<Ok<OpsJobResponse>, ProblemHttpResult> Result(HttpContext context, OpsJobResponse response) =>
        response.Succeeded
            ? TypedResults.Ok(response)
            : Problems.Create(
                context,
                StatusCodes.Status500InternalServerError,
                ProblemTypes.ServerError,
                ProblemMessages.TitleServerError,
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["code"] = OpsProblemCodes.JobFailed,
                    ["job"] = response.Job,
                    ["moreRemains"] = response.MoreRemains,
                    ["elapsedMs"] = response.ElapsedMs,
                    ["steps"] = response.Steps,
                });
}
