using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>
/// The self-service downgrade (<c>PUT /me/plan</c>) for an account whose plan comes from a running Stripe / fake
/// subscription. Manually granted plans (no running subscription) keep today's immediate downgrade.
/// <list type="bullet">
/// <item><b>free</b>: the renewal stops (<c>cancel_at_period_end</c>); the plan stays until <b>exactly</b> the
/// period (or trial) end: <c>ProExpiresAt</c> loses the late-payment grace (<c>Billing:AccessGraceDays</c>), as with
/// <see cref="CancelMySubscriptionHandler"/>. Nothing is refunded (within 14 days that is a withdrawal). A prepaid year does
/// not renew: 409 <c>subscription-not-renewing</c>.</item>
/// <item><b>Premium → Pro</b>: the provider subscription moves to Pro from the next renewal (no proration now); Premium stays
/// until then. Prepaid: 409 <c>subscription-not-renewing</c>. Already cancelled (<c>cancel_at_period_end</c>): there is no
/// next renewal, so 409 <c>subscription-canceled</c> and nothing changes.</item>
/// </list>
/// Audited (<c>billing.plan-change-scheduled</c>). The role does not change here, so no session ends. A webhook at the same
/// moment is never undone (<see cref="SubscriptionWrites"/>); a subscription that is over by then stays as it is, without an
/// e-mail or audit row.
/// </summary>
public sealed class SubscriptionPlanChanges(
    IBillingStore store,
    SubscriptionWrites writes,
    IPaymentGateway gateway,
    SubscriptionAccess access,
    IAuditLogWriter audit,
    TimeProvider timeProvider)
{
    /// <summary>
    /// Handles the downgrade through the subscription and returns true, or returns false when the account has no running
    /// provider subscription (the caller then changes the role as before).
    /// </summary>
    public async Task<bool> TryDowngradeAsync(Guid userId, RoleLevel target, string? ip, CancellationToken cancellationToken)
    {
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken);
        if (subscription is null || subscription.Provider is not (PaymentProvider.Stripe or PaymentProvider.Fake)
            || PrepaidYears.IsOver(subscription, timeProvider.GetUtcNow().UtcDateTime))
        {
            return false;
        }

        BillingPlans.RejectOrganization(subscription);
        if (subscription.RenewalMode != RenewalMode.AutoRenew || subscription.ProviderSubscriptionId is not { } providerId)
        {
            throw new StateConflictException(BillingProblemCodes.SubscriptionNotRenewing, "A prepaid year does not renew: it ends on its own.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        string change;
        if (target == RoleLevel.User)
        {
            change = "free";
            if (subscription.Status != SubscriptionStatus.CancelAtPeriodEnd)
            {
                var snapshot = await gateway.CancelAtPeriodEndAsync(providerId, cancellationToken);
                subscription = await writes.SaveAcceptedAsync(
                    subscription,
                    row => SubscriptionWrites.StopRenewal(row, snapshot, now),
                    (row, ct) => row.CurrentPeriodEnd is { } periodEnd
                        ? access.AdjustAccessEndAsync(row, periodEnd, "canceled", ct)
                        : Task.CompletedTask,
                    cancellationToken);
                if (!BillingPlans.IsRunning(subscription.Status))
                {
                    return true;
                }

                var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
                await access.SendCancellationAsync(
                    subscription, snapshot.Status, subscription.CurrentPeriodEnd ?? now, consent?.Language ?? Language.En, cancellationToken);
            }
        }
        else
        {
            if (subscription.Status == SubscriptionStatus.CancelAtPeriodEnd)
            {
                throw new StateConflictException(
                    BillingProblemCodes.SubscriptionCanceled, "The subscription is cancelled: it does not renew, so it cannot move to Pro.");
            }

            change = "pro-at-renewal";
            var snapshot = await gateway.ChangeTierAsync(providerId, BillingTier.Pro, subscription.Period, cancellationToken);
            subscription = await writes.SaveAcceptedAsync(
                subscription,
                row =>
                {
                    row.Tier = snapshot.Tier ?? BillingTier.Pro;
                    row.Period = snapshot.Period ?? row.Period;
                },
                follow: null,
                cancellationToken);
            if (!BillingPlans.IsRunning(subscription.Status))
            {
                return true;
            }
        }

        await audit.WriteAsync(
            new AuditEntry(
                userId,
                AuditActions.BillingPlanChangeScheduled,
                "Subscription",
                subscription.Id.ToString(),
                ip,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["change"] = change,
                    ["effectiveAt"] = Utc.From(subscription.CurrentPeriodEnd),
                })),
            cancellationToken);
        return true;
    }
}
