using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>A subscription whose renewal was stopped because its account is deleted.</summary>
/// <param name="Subscription">The row as it is now: it ends at the period end, or is over.</param>
/// <param name="Plan">The plan the account had from it, before anything was stopped.</param>
public sealed record StoppedRenewal(Subscription Subscription, BillingTier Plan);

/// <summary>
/// Stops the renewal of the personal subscriptions of a deleted account, so that nobody is charged for an account they cannot
/// sign in to. Nothing is refunded: the right to withdraw stays, through the public form. Shared by the deletions and by
/// <see cref="StopDeletedAccountRenewalsHandler"/>.
/// <list type="bullet">
/// <item>Normally the subscription ends at the end of the paid period, as with <see cref="CancelMySubscriptionHandler"/>. A free
/// trial ends without a charge. A restored account keeps the plan until then and can turn the renewal back on.</item>
/// <item>When a payment has failed, or the first one has not gone through, the subscription ends at once: until its end the
/// provider would go on trying the card, and before the first payment it refuses a cancellation at the period end.</item>
/// <item>A prepaid year or trial never charges on its own, and a Business subscription belongs to the company: both are left
/// alone.</item>
/// </list>
/// A provider failure is thrown (502 <c>payment-provider-error</c>), so call it <b>before</b> the account is deleted, and never
/// inside a customer lock (<see cref="SubscriptionWrites"/> takes one).
/// </summary>
public sealed partial class AccountRenewals(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionWrites writes,
    SubscriptionAccess access,
    WithdrawalProcessor withdrawals,
    IUserAccounts accounts,
    IAuditLogWriter audit,
    IEmailSender email,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<AccountRenewals> logger)
{
    private const string Reason = "account-deleted";

    /// <summary>
    /// Stops everything that can still charge the user and returns what was stopped. Repeatable: what is stopped already is not
    /// returned again.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="actorId">Who deletes it (for the audit row).</param>
    /// <param name="ip">The actor's IP (for the audit row), or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="PaymentProviderException">The provider failed: do not delete the account.</exception>
    public async Task<IReadOnlyList<StoppedRenewal>> StopAsync(Guid userId, Guid? actorId, string? ip, CancellationToken cancellationToken)
    {
        // All rows, not only the current one: two checkouts can be paid side by side, and a former Owner can hold a newer
        // Business row.
        var stopped = new List<StoppedRenewal>();
        foreach (var subscription in await store.ListSubscriptionsAsync(userId, cancellationToken))
        {
            if (CanCharge(subscription) && await StopOneAsync(subscription, actorId, ip, cancellationToken) is { } done)
            {
                stopped.Add(done);
            }
        }

        return stopped;
    }

    /// <summary>
    /// Stops one renewing personal subscription. Null when there is nothing to stop: it ends at the period end already, or the
    /// provider does not know it.
    /// </summary>
    /// <exception cref="PaymentProviderException">The provider failed.</exception>
    public async Task<StoppedRenewal?> StopOneAsync(Subscription subscription, Guid? actorId, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (await gateway.GetSubscriptionAsync(subscription.ProviderSubscriptionId!, cancellationToken) is not { } snapshot)
        {
            // Nothing can be charged, and nobody could ever delete the account if this were an error.
            LogUnknownAtProvider(logger, subscription.Id);
            return null;
        }

        var over = snapshot.Status == ProviderSubscriptionStatus.Ended;
        var endNow = over
            || snapshot.Status is ProviderSubscriptionStatus.PastDue or ProviderSubscriptionStatus.Incomplete
            || BillingPlans.OpenPaymentFailure(subscription) is not null;
        if (!endNow && snapshot.CancelAtPeriodEnd && subscription.Status == SubscriptionStatus.CancelAtPeriodEnd)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var plan = await access.KeptTierAsync(subscription, cancellationToken); // read first: ending the plan takes the level away
        var row = endNow
            ? await EndNowAsync(subscription, over, now, cancellationToken)
            : await StopAtPeriodEndAsync(subscription, now, cancellationToken);
        if (row is null)
        {
            return null;
        }

        await audit.WriteAsync(
            new AuditEntry(
                actorId,
                AuditActions.BillingSubscriptionCanceled,
                "Subscription",
                row.Id.ToString(),
                ip,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["accessUntil"] = Utc.From(endNow ? now : row.CurrentPeriodEnd ?? row.WithdrawalDeadline ?? now),
                    ["reason"] = Reason,
                })),
            cancellationToken);
        return new StoppedRenewal(row, plan);
    }

    /// <summary>
    /// Tells the customer what happened to the plan (<see cref="AccountDeletedPlanEmail"/>), one e-mail per subscription. Call it
    /// after the deletion is saved. A failed lookup or send is logged, never thrown.
    /// </summary>
    public async Task NotifyAsync(IReadOnlyList<StoppedRenewal> stopped, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stopped);
        foreach (var (subscription, plan) in stopped)
        {
            try
            {
                await SendAsync(subscription, plan, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogEmailFailed(logger, ex, subscription.Id);
            }
        }
    }

    private bool CanCharge(Subscription subscription) =>
        subscription is { OrganizationId: null, RenewalMode: RenewalMode.AutoRenew, ProviderSubscriptionId: not null }
        && subscription.Provider == gateway.Provider
        && BillingPlans.IsRunning(subscription.Status);

    /// <summary>Null when the subscription was over before its renewal could be stopped.</summary>
    private async Task<Subscription?> StopAtPeriodEndAsync(Subscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        var snapshot = await gateway.CancelAtPeriodEndAsync(subscription.ProviderSubscriptionId!, cancellationToken);
        var saved = await writes.SaveAcceptedAsync(
            subscription,
            row => SubscriptionWrites.StopRenewal(row, snapshot, now),
            (row, ct) => row.CurrentPeriodEnd is { } periodEnd
                ? access.AdjustAccessEndAsync(row, periodEnd, "canceled", ct)
                : Task.CompletedTask,
            cancellationToken);
        return BillingPlans.IsRunning(saved.Status) ? saved : null;
    }

    /// <summary>
    /// Ends the subscription now, here and (unless it is <paramref name="over"/> there) at the provider. Null when there was
    /// nothing left to end.
    /// </summary>
    private async Task<Subscription?> EndNowAsync(Subscription subscription, bool over, DateTime now, CancellationToken cancellationToken)
    {
        if (!over)
        {
            _ = await gateway.CancelNowAsync(subscription.ProviderSubscriptionId!, cancellationToken);
        }

        try
        {
            return await writes.WithCurrentAsync(
                subscription,
                async (row, ct) =>
                {
                    if (!BillingPlans.IsRunning(row.Status))
                    {
                        return over ? null : row; // the provider's event about this very cancellation was faster
                    }

                    await access.RevokeAsync(row, Reason, ct);
                    MarkEnded(row, now);
                    await store.UpdateSubscriptionAsync(row, ct);
                    return row;
                },
                cancellationToken);
        }
        catch (BillingBusyException ex)
        {
            LogLeftToTheEvent(logger, ex, subscription.Id);
            MarkEnded(subscription, now);
            return subscription;
        }
    }

    private static void MarkEnded(Subscription row, DateTime now)
    {
        row.Status = SubscriptionStatus.Ended;
        row.CanceledAt ??= now;
        _ = BillingPlans.ClearPaymentFailure(row);
    }

    private async Task SendAsync(Subscription subscription, BillingTier plan, CancellationToken cancellationToken)
    {
        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            return;
        }

        var language = account.PreferredLanguage
            ?? (await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken))?.Language
            ?? Language.En;
        var withdrawal = await withdrawals.EstimateAsync(subscription, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await email.SendAsync(
            AccountDeletedPlanEmail.Create(
                account.Email,
                language,
                plan,
                withdrawal is { Eligible: true, Refund: > 0m } ? withdrawal.Deadline : null,
                BillingPlans.ContractRef(subscription.Id),
                options.Withdrawal.ResolveTimeZone(),
                baseUrl),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "The payment provider does not know subscription {SubscriptionId} of a deleted account: nothing to stop, the row stays as it is")]
    private static partial void LogUnknownAtProvider(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "Subscription {SubscriptionId} of a deleted account is over at the payment provider, but another change held its lock: not saved here, the provider's event will do it")]
    private static partial void LogLeftToTheEvent(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The e-mail about the stopped renewal of a deleted account failed for {SubscriptionId}")]
    private static partial void LogEmailFailed(ILogger logger, Exception exception, Guid subscriptionId);
}
