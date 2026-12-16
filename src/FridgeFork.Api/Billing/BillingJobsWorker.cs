using FridgeFork.Application.Billing;

namespace FridgeFork.Api.Billing;

/// <summary>
/// The billing background job. Every <c>Billing:Jobs:IntervalMinutes</c> (default 15; first run after
/// <c>Billing:Jobs:InitialDelayMinutes</c>, default 2) it runs, each step in its own scope and each failure logged without
/// stopping the others:
/// <list type="number">
/// <item><see cref="StartDuePrepaidHandler"/>: paid prepaid years whose deferred start has come get access;</item>
/// <item><see cref="EndExpiredPrepaidHandler"/>: prepaid years that are over become Ended;</item>
/// <item><see cref="ResendConfirmationsHandler"/>: contract confirmations that never went out are re-sent;</item>
/// <item><see cref="SendPrepaidTrialPayLinksHandler"/>: pay links of prepaid free trials on trial days 4 and 6;</item>
/// <item><see cref="EndExpiredPrepaidTrialsHandler"/>: prepaid trials that ended unpaid become Ended (role removed);</item>
/// <item><see cref="SendPrepaidRenewalRemindersHandler"/>: reminders 14 and 3 days before a prepaid year ends (only with
/// <c>Billing:RenewalReminders:Enabled</c>).</item>
/// </list>
/// Steps 1–5 run only with <c>Billing:Jobs:Enabled</c> (default true; false in Testing, where tests call the handlers
/// directly). Nothing touches the database before the initial delay, so start-up and the build-time OpenAPI run stay
/// database-free.
/// </summary>
internal sealed partial class BillingJobsWorker(
    IServiceScopeFactory scopes,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<BillingJobsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Jobs.Enabled && !options.RenewalReminders.Enabled)
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(options.Jobs.InitialDelayMinutes, 0, 120)), timeProvider, stoppingToken);
            var interval = TimeSpan.FromMinutes(Math.Clamp(options.Jobs.IntervalMinutes, 1, 1440));
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One run of every enabled step.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        if (options.Jobs.Enabled)
        {
            await StepAsync<StartDuePrepaidHandler>("prepaid-start", (h, ct) => h.HandleAsync(ct), cancellationToken);
            await StepAsync<EndExpiredPrepaidHandler>("prepaid-end", (h, ct) => h.HandleAsync(ct), cancellationToken);
            await StepAsync<ResendConfirmationsHandler>("confirmations", (h, ct) => h.HandleAsync(ct), cancellationToken);
            await StepAsync<SendPrepaidTrialPayLinksHandler>("prepaid-trial-pay-links", (h, ct) => h.HandleAsync(ct), cancellationToken);
            await StepAsync<EndExpiredPrepaidTrialsHandler>("prepaid-trial-end", (h, ct) => h.HandleAsync(ct), cancellationToken);
        }

        if (options.RenewalReminders.Enabled)
        {
            await StepAsync<SendPrepaidRenewalRemindersHandler>("renewal-reminders", (h, ct) => h.HandleAsync(ct), cancellationToken);
        }
    }

    private async Task StepAsync<THandler>(string step, Func<THandler, CancellationToken, Task<BillingJobResult>> run, CancellationToken cancellationToken)
        where THandler : notnull
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await run(scope.ServiceProvider.GetRequiredService<THandler>(), cancellationToken);
            if (result.Processed > 0 || result.Failed > 0)
            {
                LogStep(logger, step, result.Processed, result.Failed);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogStepFailed(logger, ex, step);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Billing job {Step}: {Processed} done, {Failed} failed")]
    private static partial void LogStep(ILogger logger, string step, int processed, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing job {Step} failed; retried next run")]
    private static partial void LogStepFailed(ILogger logger, Exception exception, string step);
}
