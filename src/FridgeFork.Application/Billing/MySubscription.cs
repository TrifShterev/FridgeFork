using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>The signed-in user's subscription (<c>GET /api/v1/me/subscription</c>).</summary>
/// <param name="Subscription">The running subscription, else the newest ended one, else null (never subscribed).</param>
/// <param name="Payments">Every payment of every subscription of the account, newest first.</param>
/// <param name="Refunds">Every refund of those payments, newest first.</param>
/// <param name="CheckoutEnabled">True when new subscriptions can be bought (<c>Billing:CheckoutEnabled</c>).</param>
public sealed record MySubscriptionResponse(
    SubscriptionDto? Subscription,
    IReadOnlyList<SubscriptionPaymentDto> Payments,
    IReadOnlyList<SubscriptionRefundDto> Refunds,
    bool CheckoutEnabled);

/// <summary>A subscription contract.</summary>
/// <param name="Id">Subscription id.</param>
/// <param name="ContractRef">The contract reference (in the confirmation e-mail; the public withdrawal form asks for it).</param>
/// <param name="Plan">The plan (<c>proMonthly</c> … <c>premiumYearly</c>).</param>
/// <param name="Tier"><c>pro</c> or <c>premium</c>.</param>
/// <param name="Period"><c>monthly</c> or <c>yearly</c>.</param>
/// <param name="RenewalMode"><c>autoRenew</c> or <c>prepaid</c> (no renewal).</param>
/// <param name="PaymentMethod"><c>card</c>, <c>klarna</c>, <c>sepaDebit</c>, <c>mobilePay</c> or <c>bankTransfer</c>.</param>
/// <param name="Status">
/// <c>pendingStart</c> (a delayed payment not yet arrived), <c>trialing</c> (free trial with access until
/// <paramref name="TrialEndsAt"/>), <c>active</c>, <c>cancelAtPeriodEnd</c>
/// (renewal off, access until <paramref name="EndsAt"/>), <c>ended</c> or <c>withdrawn</c>. The status follows the clock,
/// whatever the webhooks and the hourly billing job have recorded: a paid prepaid year is <c>active</c> from its start and
/// <c>ended</c> from its end; a free trial whose end has passed is never <c>trialing</c> any more, but <c>active</c> when it
/// renews automatically (a failed first charge shows in <paramref name="PaymentFailedAt"/>) and <c>ended</c> when it was
/// prepaid and not paid. A prepaid year paid during its trial is <c>active</c> at once: see
/// <paramref name="TrialEndsAt"/>.
/// </param>
/// <param name="ContractConcludedAt">When the contract was concluded (UTC).</param>
/// <param name="ServiceStartsAt">Deferred start: when access begins (UTC), else null.</param>
/// <param name="ServiceStartedAt">When access began (UTC), or null.</param>
/// <param name="CurrentPeriodStart">
/// The paid period's start (UTC), or null. In the future for a prepaid year that was paid during its free trial.
/// </param>
/// <param name="CurrentPeriodEnd">The paid period's end (UTC), or null.</param>
/// <param name="RenewsAt">
/// When the next automatic charge happens (UTC), always in the future. Null when it will not renew, and while nobody knows the
/// date: a failed payment is open (<paramref name="PaymentFailedAt"/>), or the charge is due and its invoice has not been
/// reported yet.
/// </param>
/// <param name="EndsAt">When access ends without renewal (cancelled or prepaid; UTC), else null.</param>
/// <param name="CanceledAt">When renewal was stopped (UTC), or null.</param>
/// <param name="WithdrawalDeadline">The end of the 14-day withdrawal period (UTC).</param>
/// <param name="CanWithdraw">Show "Withdraw from contract here": the withdrawal period runs and no withdrawal is pending.</param>
/// <param name="CanCancel">Renewal can be stopped now.</param>
/// <param name="CanResume">Renewal can be turned back on now.</param>
/// <param name="TrialEndsAt">
/// When the free trial ends or ended (UTC), or null without one. Auto-renew: the first charge then; prepaid: the year must be
/// paid before (through the link in the contract confirmation or a reminder e-mail) or access ends. Paid during the trial, the
/// subscription is <c>active</c> while this date is still ahead: free trial until <paramref name="TrialEndsAt"/>
/// (= <paramref name="CurrentPeriodStart"/>), then the paid year until <paramref name="EndsAt"/>.
/// </param>
/// <param name="OrganizationId">
/// Set for an organization's Business subscription (shown to its Owner): no withdrawal, cancel or resume here (all
/// flags false); FridgeFork manages it.
/// </param>
/// <param name="Quantity">Business: the paid kitchens; 1 for personal plans.</param>
/// <param name="PaymentFailedAt">
/// When a charge of this running subscription failed (UTC; the first failure while it waits for a payment), or null. The
/// provider retries automatically and access continues; show "Your payment failed: pay the open invoice" with
/// <paramref name="PayInvoiceUrl"/>. Cleared when the invoice is paid or the subscription ends.
/// </param>
/// <param name="PayInvoiceUrl">
/// <c>GET /me/subscription</c> only, while <paramref name="PaymentFailedAt"/> is set: the provider's hosted page (https) where
/// the open invoice can be paid with another card; null otherwise (also when the provider has no such page or did not
/// answer: then point to the Plan page). Open it as an external link.
/// </param>
public sealed record SubscriptionDto(
    Guid Id,
    string ContractRef,
    PlanChoice Plan,
    BillingTier Tier,
    BillingPeriod Period,
    RenewalMode RenewalMode,
    PaymentMethodType PaymentMethod,
    SubscriptionStatus Status,
    DateTimeOffset ContractConcludedAt,
    DateTimeOffset? ServiceStartsAt,
    DateTimeOffset? ServiceStartedAt,
    DateTimeOffset? CurrentPeriodStart,
    DateTimeOffset? CurrentPeriodEnd,
    DateTimeOffset? RenewsAt,
    DateTimeOffset? EndsAt,
    DateTimeOffset? CanceledAt,
    DateTimeOffset? WithdrawalDeadline,
    bool CanWithdraw,
    bool CanCancel,
    bool CanResume,
    DateTimeOffset? TrialEndsAt = null,
    Guid? OrganizationId = null,
    int Quantity = 1,
    DateTimeOffset? PaymentFailedAt = null,
    string? PayInvoiceUrl = null);

/// <summary>One payment.</summary>
/// <param name="Id">Payment id.</param>
/// <param name="SubscriptionId">Its subscription.</param>
/// <param name="PaidAt">When it was paid (UTC).</param>
/// <param name="PeriodStart">The period it pays for: start (UTC).</param>
/// <param name="PeriodEnd">… and end (UTC).</param>
/// <param name="AmountNet">Without VAT.</param>
/// <param name="Vat">VAT.</param>
/// <param name="AmountGross">Total paid.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="RefundedAmount">Refunded or being refunded so far.</param>
/// <param name="IsInitial">The contract's first payment.</param>
public sealed record SubscriptionPaymentDto(
    Guid Id,
    Guid SubscriptionId,
    DateTimeOffset PaidAt,
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd,
    decimal AmountNet,
    decimal Vat,
    decimal AmountGross,
    string Currency,
    decimal RefundedAmount,
    bool IsInitial);

/// <summary>One refund.</summary>
/// <param name="Id">Refund id.</param>
/// <param name="PaymentId">The refunded payment.</param>
/// <param name="Kind"><c>withdrawal</c>, <c>serviceDefect</c> or <c>goodwill</c>.</param>
/// <param name="Amount">Refund amount.</param>
/// <param name="Currency">ISO 4217 (the payment's).</param>
/// <param name="Status"><c>pending</c>, <c>succeeded</c> or <c>failed</c>.</param>
/// <param name="CreatedAt">When it was started (UTC).</param>
/// <param name="CompletedAt">When it succeeded or failed (UTC), or null.</param>
public sealed record SubscriptionRefundDto(
    Guid Id,
    Guid PaymentId,
    RefundKind Kind,
    decimal Amount,
    string Currency,
    RefundStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>
/// Use case: the signed-in user's subscription, payments and refunds (only their own: the id comes from the token).
/// <c>canWithdraw</c> is true while the withdrawal deadline has not passed, the contract is not over and no withdrawal is
/// waiting; company members never can (they do not buy plans).
/// </summary>
public sealed class GetMySubscriptionHandler(
    IBillingStore store,
    ICurrentUser caller,
    BillingOptions options,
    TimeProvider timeProvider,
    IPaymentGateway gateway)
{
    public async Task<MySubscriptionResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken)
            ?? (await store.ListSubscriptionsAsync(userId, cancellationToken)).FirstOrDefault();
        var payments = await store.ListPaymentsForUserAsync(userId, cancellationToken);
        var refunds = await store.ListRefundsForUserAsync(userId, cancellationToken);

        SubscriptionDto? dto = null;
        if (subscription is not null)
        {
            var withdrawals = await store.ListWithdrawalsForSubscriptionAsync(subscription.Id, cancellationToken);
            var withdrawalPending = SubscriptionMapping.HasWithdrawal(withdrawals);
            dto = SubscriptionMapping.ToDto(subscription, now, withdrawalPending, SubscriptionMapping.InitialPaymentOf(subscription, payments));
            if (dto.PaymentFailedAt is not null)
            {
                dto = dto with { PayInvoiceUrl = await SubscriptionMapping.PayInvoiceUrlAsync(gateway, subscription, cancellationToken) };
            }
        }

        var currencyByPayment = payments.ToDictionary(p => p.Id, p => p.Currency);
        return new MySubscriptionResponse(
            dto,
            [.. payments.Select(SubscriptionMapping.ToDto)],
            [.. refunds.Select(r => SubscriptionMapping.ToDto(r, currencyByPayment.GetValueOrDefault(r.PaymentId, "EUR")))],
            options.CheckoutEnabled);
    }
}

/// <summary>
/// Use case: stop the renewal of the signed-in user's subscription (<c>cancel_at_period_end</c> at the provider). The role
/// stays and paid access continues until <b>exactly</b> the period (or trial) end: <c>ProExpiresAt</c> loses the
/// late-payment grace (<c>Billing:AccessGraceDays</c>), which only renewing subscriptions get. No refund (that is a
/// withdrawal). Idempotent on an
/// already cancelled subscription. A prepaid year does not renew: 409 <c>subscription-not-renewing</c>; none: 409
/// <c>no-subscription</c>. Sends the cancellation e-mail and audits <c>billing.subscription-canceled</c>. A webhook at the same
/// moment is never undone (<see cref="SubscriptionWrites"/>); a subscription that is over by then stays as it is, without an
/// e-mail or audit row.
/// </summary>
public sealed class CancelMySubscriptionHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionWrites writes,
    SubscriptionAccess access,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<SubscriptionDto> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken)
            ?? throw new StateConflictException(BillingProblemCodes.NoSubscription, "There is no running subscription.");
        BillingPlans.RejectOrganization(subscription);
        if (subscription.RenewalMode != RenewalMode.AutoRenew || subscription.ProviderSubscriptionId is null)
        {
            throw new StateConflictException(BillingProblemCodes.SubscriptionNotRenewing, "A prepaid year does not renew.");
        }

        if (subscription.Status != SubscriptionStatus.CancelAtPeriodEnd)
        {
            var snapshot = await gateway.CancelAtPeriodEndAsync(subscription.ProviderSubscriptionId, cancellationToken);
            subscription = await writes.SaveAcceptedAsync(
                subscription,
                row => SubscriptionWrites.StopRenewal(row, snapshot, now),
                (row, ct) => row.CurrentPeriodEnd is { } periodEnd
                    ? access.AdjustAccessEndAsync(row, periodEnd, "canceled", ct)
                    : Task.CompletedTask,
                cancellationToken);
            if (BillingPlans.IsRunning(subscription.Status))
            {
                var accessUntil = subscription.CurrentPeriodEnd ?? subscription.WithdrawalDeadline ?? now;
                await audit.WriteAsync(
                    new AuditEntry(
                        userId,
                        AuditActions.BillingSubscriptionCanceled,
                        "Subscription",
                        subscription.Id.ToString(),
                        caller.IpAddress,
                        JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["accessUntil"] = Utc.From(accessUntil),
                        })),
                    cancellationToken);
                await access.SendCancellationAsync(subscription, snapshot.Status, accessUntil, language, cancellationToken);
            }
        }

        var withdrawals = await store.ListWithdrawalsForSubscriptionAsync(subscription.Id, cancellationToken);
        return SubscriptionMapping.ToDto(subscription, now, SubscriptionMapping.HasWithdrawal(withdrawals));
    }
}

/// <summary>
/// Use case: turn the renewal back on while the cancelled period still runs; the plan end gets the late-payment grace back
/// (period or trial end + <c>Billing:AccessGraceDays</c>). Idempotent on a renewing subscription. Not cancelled / prepaid:
/// 409 <c>subscription-not-canceled</c>; none: 409 <c>no-subscription</c>. Audits <c>billing.subscription-resumed</c> and sends
/// an e-mail with the plan and the next charge (only when the renewal was really turned back on, not for a repeat). A webhook at
/// the same moment is never undone (<see cref="SubscriptionWrites"/>); a subscription that is over by then stays as it is,
/// without an e-mail or audit row.
/// </summary>
public sealed class ResumeMySubscriptionHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionWrites writes,
    SubscriptionAccess access,
    IAuditLogWriter audit,
    ICurrentUser caller,
    BillingOptions options,
    TimeProvider timeProvider)
{
    public async Task<SubscriptionDto> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken)
            ?? throw new StateConflictException(BillingProblemCodes.NoSubscription, "There is no running subscription.");
        BillingPlans.RejectOrganization(subscription);
        if (subscription.RenewalMode != RenewalMode.AutoRenew || subscription.ProviderSubscriptionId is null)
        {
            throw new StateConflictException(BillingProblemCodes.SubscriptionNotCanceled, "This subscription cannot be resumed.");
        }

        if (subscription.Status == SubscriptionStatus.CancelAtPeriodEnd)
        {
            var snapshot = await gateway.ResumeAsync(subscription.ProviderSubscriptionId, cancellationToken);
            subscription = await writes.SaveAcceptedAsync(
                subscription,
                row =>
                {
                    if (row.Status == SubscriptionStatus.CancelAtPeriodEnd) // else the provider's event was faster
                    {
                        row.Status = SubscriptionMapping.ResumedStatus(row, now);
                        row.CanceledAt = null;
                    }
                },
                (row, ct) => row.CurrentPeriodEnd is { } periodEnd
                    ? access.AdjustAccessEndAsync(row, options.AccessUntil(row, periodEnd), "resumed", ct)
                    : Task.CompletedTask,
                cancellationToken);
            if (BillingPlans.IsRunning(subscription.Status))
            {
                await audit.WriteAsync(
                    new AuditEntry(userId, AuditActions.BillingSubscriptionResumed, "Subscription", subscription.Id.ToString(), caller.IpAddress),
                    cancellationToken);
                await access.SendResumedAsync(subscription, snapshot.Status, language, cancellationToken);
            }
        }

        var withdrawals = await store.ListWithdrawalsForSubscriptionAsync(subscription.Id, cancellationToken);
        return SubscriptionMapping.ToDto(subscription, now, SubscriptionMapping.HasWithdrawal(withdrawals));
    }
}

/// <summary>Entity → DTO mapping of billing rows.</summary>
public static class SubscriptionMapping
{
    /// <summary>True when a withdrawal of the subscription was received or done (unmatched or rejected ones do not count).</summary>
    public static bool HasWithdrawal(IEnumerable<WithdrawalRequest> withdrawals) =>
        withdrawals.Any(w => w.Status is WithdrawalStatus.Received or WithdrawalStatus.Refunded or WithdrawalStatus.NoPayment);

    /// <summary>The subscription's initial payment (the oldest one) among <paramref name="payments"/>, or null.</summary>
    public static SubscriptionPayment? InitialPaymentOf(Subscription s, IEnumerable<SubscriptionPayment> payments)
    {
        ArgumentNullException.ThrowIfNull(s);
        return payments.Where(p => p.SubscriptionId == s.Id && p.IsInitial).MinBy(p => p.PaidAt);
    }

    /// <summary>
    /// The subscription with its derived flags at <paramref name="nowUtc"/>. Its status and dates are the effective ones
    /// (<see cref="PrepaidYears.StateOf"/>), and so are the flags and dates derived from them: pass
    /// <paramref name="initialPayment"/> for a subscription that may be prepaid, because without it a paid year that has started
    /// but is not recorded yet still shows as <c>pendingStart</c>, and one paid at the end of its trial as <c>ended</c>.
    /// </summary>
    public static SubscriptionDto ToDto(Subscription s, DateTime nowUtc, bool withdrawalPending, SubscriptionPayment? initialPayment = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        var state = PrepaidYears.StateOf(s, initialPayment, nowUtc);
        var running = BillingPlans.IsRunning(state.Status);
        var organization = BillingPlans.IsOrganization(s);
        var autoRenew = s.RenewalMode == RenewalMode.AutoRenew && s.ProviderSubscriptionId is not null;
        var due = state.Status switch
        {
            SubscriptionStatus.Active => state.CurrentPeriodEnd,
            SubscriptionStatus.Trialing => s.TrialEndsAt ?? state.CurrentPeriodEnd,
            SubscriptionStatus.PendingStart => s.ServiceStartsAt ?? state.CurrentPeriodEnd,
            _ => null,
        };
        var renewsAt = autoRenew ? BillingPlans.NextCharge(s, due, nowUtc) : null;
        DateTime? endsAt = state.Status == SubscriptionStatus.CancelAtPeriodEnd || (running && s.RenewalMode == RenewalMode.Prepaid)
            ? state.CurrentPeriodEnd
            : null;
        var canWithdraw = !organization && running && !withdrawalPending && s.WithdrawalDeadline is { } deadline && nowUtc <= deadline;
        var selfService = autoRenew && !organization;
        return new SubscriptionDto(
            s.Id,
            BillingPlans.ContractRef(s.Id),
            BillingPlans.ChoiceOf(s.Tier, s.Period),
            s.Tier,
            s.Period,
            s.RenewalMode,
            s.PaymentMethodType,
            state.Status,
            Utc.From(s.ContractConcludedAt),
            Utc.From(s.ServiceStartsAt),
            Utc.From(state.ServiceStartedAt),
            Utc.From(state.CurrentPeriodStart),
            Utc.From(state.CurrentPeriodEnd),
            Utc.From(renewsAt),
            Utc.From(endsAt),
            Utc.From(state.CanceledAt),
            Utc.From(s.WithdrawalDeadline),
            canWithdraw,
            selfService && state.Status is SubscriptionStatus.Active or SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing,
            selfService && state.Status == SubscriptionStatus.CancelAtPeriodEnd,
            Utc.From(s.TrialEndsAt),
            s.OrganizationId,
            Math.Max(1, s.Quantity),
            Utc.From(BillingPlans.OpenPaymentFailure(s)));
    }

    /// <summary>
    /// The hosted page of the subscription's failed invoice (https), read from the provider only while a payment failure is
    /// open; null when there is none, the invoice is paid by now, or the provider does not answer (the page then links the
    /// Plan page instead).
    /// </summary>
    public static async Task<string?> PayInvoiceUrlAsync(IPaymentGateway gateway, Subscription s, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(s);
        if (BillingPlans.OpenPaymentFailure(s) is null || s.PaymentFailedInvoiceId is not { Length: > 0 } invoiceId)
        {
            return null;
        }

        try
        {
            var invoice = await gateway.GetInvoiceAsync(invoiceId, cancellationToken);
            return invoice is { Paid: false } ? BillingPlans.SafePayUrl(invoice.HostedUrl) : null;
        }
        catch (PaymentProviderException)
        {
            return null; // the provider is down: the banner still shows, with the Plan page link
        }
    }

    /// <summary>
    /// The status a subscription returns to when its renewal is turned back on: <see cref="SubscriptionStatus.Trialing"/>
    /// while the free trial still runs, else <see cref="SubscriptionStatus.PendingStart"/> before any access, else
    /// <see cref="SubscriptionStatus.Active"/>.
    /// </summary>
    public static SubscriptionStatus ResumedStatus(Subscription s, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(s);
        return BillingPlans.InFreeTrial(s, nowUtc)
            ? SubscriptionStatus.Trialing
            : s.ServiceStartedAt is null ? SubscriptionStatus.PendingStart : SubscriptionStatus.Active;
    }

    public static SubscriptionPaymentDto ToDto(SubscriptionPayment p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new SubscriptionPaymentDto(
            p.Id,
            p.SubscriptionId,
            Utc.From(p.PaidAt),
            Utc.From(p.PeriodStart),
            Utc.From(p.PeriodEnd),
            p.AmountNet,
            p.Vat,
            p.AmountGross,
            p.Currency,
            p.RefundedAmount,
            p.IsInitial);
    }

    public static SubscriptionRefundDto ToDto(Refund r, string currency)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new SubscriptionRefundDto(r.Id, r.PaymentId, r.Kind, r.Amount, currency, r.Status, Utc.From(r.CreatedAt), Utc.From(r.CompletedAt));
    }
}
