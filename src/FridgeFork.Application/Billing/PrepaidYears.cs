using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>Where a subscription really is at a moment, whatever the billing job has recorded so far.</summary>
/// <param name="Status">The effective status.</param>
/// <param name="ServiceStartedAt">When access began (UTC), or null.</param>
/// <param name="CurrentPeriodStart">The paid period's start (UTC), or null.</param>
/// <param name="CurrentPeriodEnd">The paid period's end (UTC), or null.</param>
/// <param name="CanceledAt">When it was stopped or ended (UTC), or null.</param>
public readonly record struct SubscriptionState(
    SubscriptionStatus Status, DateTime? ServiceStartedAt, DateTime? CurrentPeriodStart, DateTime? CurrentPeriodEnd, DateTime? CanceledAt = null);

/// <summary>The plan a paid prepaid year gives.</summary>
/// <param name="Level">Pro or Premium.</param>
/// <param name="Until">The year's end (UTC).</param>
public sealed record PrepaidPlan(RoleLevel Level, DateTime Until);

/// <summary>
/// The one place that decides, by the clock, whether a prepaid year has started or is over and whether a free trial is over
/// (<see cref="StateOf"/>; the trial of an auto-renewing subscription too). The billing job
/// (<see cref="StartDuePrepaidHandler"/>, <see cref="EndExpiredPrepaidHandler"/>) runs only hourly, so a customer who renewed
/// would otherwise lose the paid plan between the end of the old year and the next run. Everything that derives access or shows
/// the current plan asks here: the account's roles (access token, <c>GET /me</c>, capabilities, quotas), the subscription DTO,
/// the admin views, checkout and role changes. The job uses the same rule and then writes the result down.
/// </summary>
public static class PrepaidYears
{
    /// <summary>
    /// True when the year has started by the clock but is not recorded as started: a <b>personal</b>, prepaid subscription in
    /// <see cref="SubscriptionStatus.PendingStart"/> whose <see cref="Subscription.ServiceStartsAt"/> has come, whose initial
    /// payment was made and not refunded in full, and whose year is not over. So an unpaid, refunded, withdrawn or ended
    /// contract never matches.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="initialPayment">Its payment with <see cref="SubscriptionPayment.IsInitial"/>, or null when nothing was paid.</param>
    /// <param name="nowUtc">The moment.</param>
    public static bool HasStarted(Subscription subscription, SubscriptionPayment? initialPayment, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.Status == SubscriptionStatus.PendingStart
            && subscription.RenewalMode == RenewalMode.Prepaid
            && subscription.OrganizationId is null
            && subscription.ServiceStartsAt is { } start && start <= nowUtc
            && initialPayment is not null
            && !IsRefunded(initialPayment)
            && PeriodEnd(subscription, initialPayment) > nowUtc;
    }

    /// <summary>True when an Active prepaid year is over by the clock but not yet recorded as Ended.</summary>
    public static bool IsOver(Subscription subscription, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.RenewalMode == RenewalMode.Prepaid
            && subscription.Status == SubscriptionStatus.Active
            && subscription.CurrentPeriodEnd is { } end && end <= nowUtc;
    }

    /// <summary>
    /// True when the year's start has come but its payment was refunded in full, so it never starts: Ended by the clock, not
    /// yet recorded.
    /// </summary>
    public static bool IsRefundedBeforeStart(Subscription subscription, SubscriptionPayment? initialPayment, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.Status == SubscriptionStatus.PendingStart
            && subscription.RenewalMode == RenewalMode.Prepaid
            && subscription.OrganizationId is null
            && subscription.ServiceStartsAt is { } start && start <= nowUtc
            && initialPayment is not null && IsRefunded(initialPayment);
    }

    /// <summary>
    /// True when a prepaid free trial is over by the clock and nothing pays for the year after it: Ended, whether the billing job
    /// (<see cref="EndExpiredPrepaidTrialsHandler"/>) has recorded it or not.
    /// </summary>
    public static bool IsLapsedTrial(Subscription subscription, SubscriptionPayment? initialPayment, DateTime nowUtc) =>
        TrialIsOver(subscription, nowUtc)
        && subscription.RenewalMode == RenewalMode.Prepaid
        && (initialPayment is null || IsRefunded(initialPayment));

    /// <summary>True while the row still says Trialing although the trial's end has passed.</summary>
    private static bool TrialIsOver(Subscription subscription, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.Status == SubscriptionStatus.Trialing && subscription.TrialEndsAt is { } end && end <= nowUtc;
    }

    /// <summary>True when the whole payment was given back (or is being given back): the year must not start.</summary>
    public static bool IsRefunded(SubscriptionPayment payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        return payment.RefundedAmount > 0m && payment.RefundedAmount >= payment.AmountGross;
    }

    /// <summary>The end of the paid year.</summary>
    public static DateTime PeriodEnd(Subscription subscription, SubscriptionPayment? initialPayment)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.CurrentPeriodEnd
            ?? initialPayment?.PeriodEnd
            ?? (subscription.ServiceStartsAt ?? subscription.ContractConcludedAt).AddYears(1);
    }

    /// <summary>
    /// The effective state: Active for a year that <see cref="HasStarted"/>, Ended for one that <see cref="IsOver"/> or
    /// <see cref="IsRefundedBeforeStart"/>. A free trial whose end has passed is no trial any more: Ended when it was prepaid and
    /// is not paid (<see cref="IsLapsedTrial"/>), else Active (an auto-renewing one waits for its first invoice; a failed charge
    /// shows as <see cref="Subscription.PaymentFailedAt"/>). Everything else is as stored. The stored row is not touched.
    /// </summary>
    public static SubscriptionState StateOf(Subscription subscription, SubscriptionPayment? initialPayment, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (HasStarted(subscription, initialPayment, nowUtc))
        {
            return new SubscriptionState(
                SubscriptionStatus.Active,
                subscription.ServiceStartedAt ?? subscription.ServiceStartsAt,
                subscription.CurrentPeriodStart ?? initialPayment!.PeriodStart,
                PeriodEnd(subscription, initialPayment),
                subscription.CanceledAt);
        }

        var stored = new SubscriptionState(
            subscription.Status,
            subscription.ServiceStartedAt,
            subscription.CurrentPeriodStart,
            subscription.CurrentPeriodEnd,
            subscription.CanceledAt);
        if (IsLapsedTrial(subscription, initialPayment, nowUtc))
        {
            return stored with { Status = SubscriptionStatus.Ended, CanceledAt = subscription.CanceledAt ?? subscription.TrialEndsAt };
        }

        if (TrialIsOver(subscription, nowUtc))
        {
            // Prepaid and paid: the webhook has recorded the payment and is about to save the year on the row.
            return subscription.RenewalMode == RenewalMode.Prepaid
                ? stored with { Status = SubscriptionStatus.Active, CurrentPeriodStart = initialPayment!.PeriodStart, CurrentPeriodEnd = initialPayment.PeriodEnd }
                : stored with { Status = SubscriptionStatus.Active };
        }

        return IsOver(subscription, nowUtc) || IsRefundedBeforeStart(subscription, initialPayment, nowUtc)
            ? stored with { Status = SubscriptionStatus.Ended }
            : stored;
    }

    /// <summary>
    /// The plan an account gets from years that <see cref="HasStarted"/> (the one that started last), or null. The caller
    /// leaves out accounts the job would not grant either: deleted accounts, organization members, Admins.
    /// </summary>
    public static PrepaidPlan? StartedPlan(IEnumerable<(Subscription Subscription, SubscriptionPayment? InitialPayment)> years, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(years);
        return years
            .Where(y => HasStarted(y.Subscription, y.InitialPayment, nowUtc))
            .OrderByDescending(y => y.Subscription.ServiceStartsAt)
            .Select(y => new PrepaidPlan(BillingPlans.LevelOf(y.Subscription.Tier), PeriodEnd(y.Subscription, y.InitialPayment)))
            .FirstOrDefault();
    }
}
