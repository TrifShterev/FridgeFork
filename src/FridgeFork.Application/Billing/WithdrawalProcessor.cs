using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>A withdrawal notice as received, before it is matched or processed.</summary>
/// <param name="Channel">Account (the online withdrawal function), PublicForm or AdminRecorded (e-mail / post).</param>
/// <param name="ReceivedAtUtc">When the notice was received (the account / form: now; recorded: as the admin says).</param>
/// <param name="ActorId">Who acted: the signed-in user (Account), the recording admin, or null (public form).</param>
/// <param name="ActorIp">The actor's IP (audit), or null.</param>
/// <param name="Name">The name given (public form / recorded), or null.</param>
/// <param name="Email">The e-mail given (public form / recorded), or null.</param>
/// <param name="ContractRef">The contract reference given, or null.</param>
/// <param name="Language">The request language (e-mails fall back to it when the account has no preferred language).</param>
/// <param name="ActorSessionId">The account channel's own session (kept when the other sessions end), or null.</param>
public sealed record WithdrawalNotice(
    WithdrawalChannel Channel,
    DateTime ReceivedAtUtc,
    Guid? ActorId,
    string? ActorIp,
    string? Name,
    string? Email,
    string? ContractRef,
    Language Language,
    Guid? ActorSessionId = null)
{
    public override string ToString() => $"WithdrawalNotice {{ Channel = {Channel} }}";
}

/// <summary>
/// The compensation rule gates (plan "Backend" step 3). A deduction is used only when <see cref="AllPass"/>; otherwise the
/// compensation is 0 and the refund is the full payment.
/// </summary>
/// <param name="OptionEnabled"><c>Billing:Withdrawal:ProportionateCompensationEnabled</c>.</param>
/// <param name="ConsentFound">A consent row is linked to the subscription.</param>
/// <param name="ConsentTicked">The "start now" box was ticked.</param>
/// <param name="ConsentBeforeServiceStart">The consent was given before the service started.</param>
/// <param name="NotPreTicked">The box was <b>not</b> pre-ticked (<c>InitiallyTicked == false</c>): an express request.</param>
/// <param name="WordingApproved">The consent wording version is in <c>ApprovedConsentWordingVersions</c>.</param>
/// <param name="ConfirmationSent">The durable confirmation was sent (<c>ConfirmationSentAt</c> set).</param>
/// <param name="ServiceStarted">The service had started before the notice (else: nothing supplied, full refund).</param>
public sealed record WithdrawalGates(
    bool OptionEnabled,
    bool ConsentFound,
    bool ConsentTicked,
    bool ConsentBeforeServiceStart,
    bool NotPreTicked,
    bool WordingApproved,
    bool ConfirmationSent,
    bool ServiceStarted)
{
    /// <summary>True only when every gate holds.</summary>
    public bool AllPass =>
        OptionEnabled && ConsentFound && ConsentTicked && ConsentBeforeServiceStart && NotPreTicked && WordingApproved && ConfirmationSent && ServiceStarted;
}

/// <summary>What a withdrawal at a moment would refund.</summary>
/// <param name="IneligibleReason">Null when the contract can be withdrawn; else a <see cref="BillingProblemCodes"/> value.</param>
/// <param name="Payment">The initial payment, or null (nothing paid yet → <see cref="NoPayment"/>).</param>
/// <param name="NoPayment">Nothing was paid yet (a free trial): cancel only, access ends now.</param>
/// <param name="PaidGross">The initial payment's total (0 without one).</param>
/// <param name="Remaining">What is left to refund of it (after earlier refunds).</param>
/// <param name="Compensation">The deduction used (0 unless every gate holds).</param>
/// <param name="Refund">What would be refunded: paid − compensation, at most <paramref name="Remaining"/>.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="Gates">The rule gates.</param>
/// <param name="Calculation">The pure calculation (whether or not it is used), or null when the service had not started.</param>
/// <param name="Deadline">The withdrawal deadline.</param>
public sealed record WithdrawalEstimate(
    string? IneligibleReason,
    SubscriptionPayment? Payment,
    bool NoPayment,
    decimal PaidGross,
    decimal Remaining,
    decimal Compensation,
    decimal Refund,
    string Currency,
    WithdrawalGates Gates,
    WithdrawalCompensationResult? Calculation,
    DateTime Deadline)
{
    public bool Eligible => IneligibleReason is null;
}

/// <summary>How <see cref="WithdrawalProcessor.ProcessAsync"/> ended.</summary>
public enum WithdrawalProcessOutcome
{
    /// <summary>A new notice was processed (or an unfinished one resumed).</summary>
    Processed = 0,

    /// <summary>The subscription was already withdrawn: the earlier request is returned, nothing else happens.</summary>
    AlreadyReceived = 1,

    /// <summary>Stored as <see cref="WithdrawalStatus.Rejected"/> (period over / not eligible) for a person to answer.</summary>
    Rejected = 2,

    /// <summary>No subscription matched: stored as <see cref="WithdrawalStatus.Unmatched"/> for the admin queue.</summary>
    Unmatched = 3,
}

/// <summary>The stored request and what happened.</summary>
public sealed record WithdrawalProcessResult(WithdrawalRequest Withdrawal, WithdrawalProcessOutcome Outcome, string Currency);

/// <summary>
/// The statutory withdrawal (CRD art. 9–16), shared by the online withdrawal function (<c>POST /me/subscription/withdraw</c>),
/// the public form (<c>POST /withdrawals</c>) and admin-recorded notices (<c>POST /admin/withdrawals</c>). Steps:
/// <list type="number">
/// <item><b>Idempotent.</b> A subscription already withdrawn (<c>Refunded</c> / <c>NoPayment</c>) returns that request; an
/// unfinished one (<c>Received</c>: the refund or the provider cancel failed) is resumed with its original receipt time.</item>
/// <item><b>Eligibility</b> at the receipt time: a running subscription, a consumer (not a company member, company admin
/// or staff), <see cref="WithdrawalWindow.IsOpen"/> on <c>ContractConcludedAt</c>, the initial contract only (no renewal
/// payment yet). Ineligible: 409 for the account channel; stored as <c>Rejected</c> (and acknowledged) otherwise.</item>
/// <item><b>No payment yet</b> (a free trial, auto-renew or prepaid): cancel at once, access ends → <c>NoPayment</c>.</item>
/// <item><b>Compensation</b> by <see cref="WithdrawalCompensation.Calculate"/>, used only when every
/// <see cref="WithdrawalGates"/> holds; else 0 (full refund). A prepaid year withdrawn before <c>ServiceStartsAt</c> is a full
/// refund. <c>CalculationJson</c> stores the inputs and every gate's outcome.</item>
/// <item><b>Refund</b>: reserved under a row lock (<see cref="IBillingStore.ReserveRefundAsync"/>), then refunded at the
/// provider with the refund id as idempotency key.</item>
/// <item><b>Cancel now</b> at the provider.</item>
/// <item><b>Access</b>: role User, <c>ProExpiresAt</c> null (when the subscription had granted access), then the subscription
/// becomes <c>Withdrawn</c>, and the sessions end (all of them; for the account channel all but the current one, which the web
/// app refreshes). The row changes after the access: when the request stops in between, the provider's own "subscription
/// deleted" event still finds a running row and takes the plan away. Both happen under the customer lock, on the row as it is
/// then (<see cref="SubscriptionWrites"/>): access that a webhook gave meanwhile goes too, and a row that the "deleted" event
/// has ended already becomes <c>Withdrawn</c> all the same.</item>
/// <item><b>Paid meanwhile.</b> When there was no payment at the start but there is one now, it is refunded by the same rules:
/// no money of a withdrawn contract stays with FridgeFork.</item>
/// <item><b>Durable acknowledgement</b> (<see cref="WithdrawalReceivedEmail"/>: date and time of receipt, Helsinki and UTC),
/// plus <see cref="RefundIssuedEmail"/> when a refund went out; audit <c>billing.withdrawal-received</c>;
/// <c>RefundDueBy</c> = receipt + 14 days.</item>
/// </list>
/// A provider failure in the refund or cancel step never loses the notice: it stays <c>Received</c> (the admin queue shows
/// it, overdue after <c>RefundDueBy</c>) and is resumed by the next withdraw call for the same subscription. The same holds when
/// the customer lock is not granted in time (<see cref="BillingBusyException"/>, 503 <c>billing-busy</c>).
/// </summary>
public sealed partial class WithdrawalProcessor(
    IBillingStore store,
    SubscriptionWrites writes,
    IPaymentGateway gateway,
    IUserAdministration users,
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    SubscriptionAccess access,
    IAuditLogWriter audit,
    IEmailSender email,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<WithdrawalProcessor> logger)
{
    /// <summary>Days after receipt by which the refund must be made (CRD art. 13(1)).</summary>
    public const int RefundDays = 14;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The withdrawal request that already covers the subscription (Received, Refunded or NoPayment), or null.</summary>
    public async Task<WithdrawalRequest?> FindActiveAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        (await store.ListWithdrawalsForSubscriptionAsync(subscriptionId, cancellationToken))
            .FirstOrDefault(w => w.Status is WithdrawalStatus.Refunded or WithdrawalStatus.NoPayment or WithdrawalStatus.Received);

    /// <summary>What withdrawing <paramref name="subscription"/> at <paramref name="noticeAtUtc"/> would do. No writes.</summary>
    public async Task<WithdrawalEstimate> EstimateAsync(Subscription subscription, DateTime noticeAtUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var withdrawal = options.Withdrawal;
        var tz = withdrawal.ResolveTimeZone();
        var deadline = WithdrawalWindow.Deadline(subscription.ContractConcludedAt, withdrawal.PeriodDays, tz);
        var payments = await store.ListPaymentsAsync(subscription.Id, cancellationToken);

        string? reason = null;
        if (BillingPlans.IsOrganization(subscription))
        {
            reason = BillingProblemCodes.OrganizationSubscription; // B2B: no consumer withdrawal right
        }
        else if (!BillingPlans.IsRunning(subscription.Status)
            || (subscription.RenewalMode == RenewalMode.AutoRenew && payments.Any(p => !p.IsInitial)))
        {
            // A prepaid contract has no renewal: a further payment there is the same year paid twice, and takes no right away.
            reason = BillingProblemCodes.WithdrawalNotEligible; // over, or a renewal was already charged (initial contract only)
        }
        else if (await users.FindAsync(subscription.UserId, cancellationToken) is not { } account
            || account.IsOrganizationMember || account.IsCompanyAdmin || account.Level >= RoleLevel.Admin)
        {
            reason = BillingProblemCodes.WithdrawalNotEligible; // consumers only
        }
        else if (!WithdrawalWindow.IsOpen(subscription.ContractConcludedAt, noticeAtUtc, withdrawal.PeriodDays, tz))
        {
            reason = BillingProblemCodes.WithdrawalPeriodOver;
        }

        var payment = await ContractPaymentAsync(subscription, payments, cancellationToken);
        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
        var serviceStarted = subscription.ServiceStartedAt is { } started && started <= noticeAtUtc;
        var gates = new WithdrawalGates(
            withdrawal.ProportionateCompensationEnabled,
            consent is not null,
            consent?.Ticked == true,
            consent is not null && subscription.ServiceStartedAt is { } s && consent.ConsentedAt < s,
            consent is { InitiallyTicked: false },
            consent is not null && withdrawal.ApprovedConsentWordingVersions.Contains(consent.WordingVersion, StringComparer.Ordinal),
            consent?.ConfirmationSentAt is not null,
            serviceStarted);

        if (payment is null)
        {
            return new WithdrawalEstimate(reason, null, NoPayment: true, 0m, 0m, 0m, 0m, consent?.Currency ?? "EUR", gates, null, deadline);
        }

        var paid = payment.AmountGross;
        var remaining = Math.Max(0m, paid - payment.RefundedAmount);
        WithdrawalCompensationResult? calculation = serviceStarted
            ? WithdrawalCompensation.Calculate(paid, payment.PeriodStart, payment.PeriodEnd, subscription.ServiceStartedAt!.Value, noticeAtUtc)
            : null;
        var compensation = gates.AllPass && calculation is not null ? calculation.Compensation : 0m;
        var refund = Math.Clamp(paid - compensation, 0m, remaining);
        return new WithdrawalEstimate(reason, payment, NoPayment: false, paid, remaining, compensation, refund, payment.Currency, gates, calculation, deadline);
    }

    /// <summary>
    /// The payment a withdrawal gives back: the contract's initial one (the oldest). A prepaid year can have been paid twice, and
    /// an admin may have given back the first payment instead of the second: then the one that is left is the customer's money.
    /// A withdrawal that has begun to refund a payment stays with that payment.
    /// </summary>
    private async Task<SubscriptionPayment?> ContractPaymentAsync(
        Subscription subscription, IReadOnlyList<SubscriptionPayment> payments, CancellationToken cancellationToken)
    {
        var initial = SubscriptionMapping.InitialPaymentOf(subscription, payments);
        return subscription.RenewalMode == RenewalMode.Prepaid
            && initial is not null && PrepaidYears.IsRefunded(initial)
            && payments.FirstOrDefault(p => !PrepaidYears.IsRefunded(p)) is { } left
            && !(await store.ListRefundsForPaymentAsync(initial.Id, cancellationToken)).Any(r => r.Kind == RefundKind.Withdrawal)
                ? left
                : initial;
    }

    /// <summary>Stores a notice no subscription matched (public form / recorded), for the admin queue. Audited.</summary>
    public async Task<WithdrawalProcessResult> RecordUnmatchedAsync(WithdrawalNotice notice, Guid? userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var row = NewRow(notice, null, userId, WithdrawalStatus.Unmatched);
        row.CalculationJson = JsonSerializer.Serialize(new { reason = "unmatched" }, Json);
        await store.AddWithdrawalAsync(row, cancellationToken);
        await AuditAsync(notice, row, cancellationToken);
        return new WithdrawalProcessResult(row, WithdrawalProcessOutcome.Unmatched, "EUR");
    }

    /// <summary>Processes a notice for a matched subscription (see the class summary). The caller has checked ownership.</summary>
    public async Task<WithdrawalProcessResult> ProcessAsync(Subscription subscription, WithdrawalNotice notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(notice);

        var existing = await FindActiveAsync(subscription.Id, cancellationToken);
        if (existing is { Status: WithdrawalStatus.Refunded or WithdrawalStatus.NoPayment })
        {
            var currency = (await store.FindInitialPaymentAsync(subscription.Id, cancellationToken))?.Currency ?? "EUR";
            return new WithdrawalProcessResult(existing, WithdrawalProcessOutcome.AlreadyReceived, currency);
        }

        var receivedAt = existing?.ReceivedAt ?? notice.ReceivedAtUtc;
        var estimate = await EstimateAsync(subscription, receivedAt, cancellationToken);

        if (existing is null && !estimate.Eligible)
        {
            if (notice.Channel == WithdrawalChannel.Account)
            {
                throw new StateConflictException(estimate.IneligibleReason!, "This contract cannot be withdrawn from here.");
            }

            return await RejectAsync(subscription, notice, estimate, cancellationToken);
        }

        var row = existing ?? NewRow(notice, subscription.Id, subscription.UserId, WithdrawalStatus.Received);
        row.RefundDueBy ??= receivedAt.AddDays(RefundDays);
        row.CompensationAmount = estimate.NoPayment ? null : estimate.Compensation;
        row.RefundAmount = estimate.NoPayment ? null : estimate.Refund;
        row.CalculationJson = CalculationJson(subscription, estimate, receivedAt);
        if (existing is null)
        {
            // Stored first: whatever fails next, the notice (and its receipt time) is on record.
            await store.AddWithdrawalAsync(row, cancellationToken);
        }

        // Read before the refund and the cancel change the rows: a year that has started by the clock gives access although
        // the billing job has not recorded the start (PrepaidYears).
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var accessGranted = subscription.ServiceStartedAt is not null || PrepaidYears.HasStarted(subscription, estimate.Payment, now);
        var refund = estimate.NoPayment || estimate.Payment is null
            ? new RefundStep(Issued: false, Failed: false, Amount: 0m)
            : await RefundAsync(subscription, estimate, notice, now, cancellationToken);
        var cancelled = await CancelAtProviderAsync(subscription, cancellationToken);

        subscription = await writes.WithCurrentAsync(
            subscription,
            async (current, ct) =>
            {
                accessGranted |= current.ServiceStartedAt is not null; // a webhook can have given it meanwhile
                if (accessGranted)
                {
                    await access.RevokeAsync(current, "withdrawn", ct);
                }

                await MarkWithdrawnAsync(current, now, ct);
                return current;
            },
            cancellationToken);
        if (accessGranted)
        {
            await EndSessionsAsync(subscription.UserId, notice, now, cancellationToken);
        }

        if (estimate.NoPayment
            && await EstimateAsync(subscription, receivedAt, cancellationToken) is { NoPayment: false } paidMeanwhile)
        {
            // Whether the contract can be withdrawn was decided above; the row is Withdrawn by now, so only the amounts count.
            estimate = paidMeanwhile with { IneligibleReason = estimate.IneligibleReason };
            refund = await RefundAsync(subscription, estimate, notice, now, cancellationToken);
            row.CompensationAmount = estimate.Compensation;
            row.CalculationJson = CalculationJson(subscription, estimate, receivedAt);
        }

        row.RefundAmount = estimate.NoPayment ? null : refund.Amount;
        row.Status = estimate.NoPayment ? (cancelled ? WithdrawalStatus.NoPayment : WithdrawalStatus.Received)
            : !refund.Failed && cancelled ? WithdrawalStatus.Refunded
            : WithdrawalStatus.Received;

        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        var language = account?.PreferredLanguage ?? notice.Language;
        if (account is not null && row.AckSentAt is null
            && await TrySendAsync(WithdrawalReceivedEmail.Create(account.Email, language, Acknowledgement(subscription, row, estimate)), row.Id, cancellationToken))
        {
            row.AckSentAt = timeProvider.GetUtcNow().UtcDateTime;
        }

        if (account is not null && refund.Issued && refund.Amount > 0m)
        {
            _ = await TrySendAsync(
                RefundIssuedEmail.Create(
                    account.Email,
                    language,
                    new RefundNotice(BillingPlans.ContractRef(subscription.Id), RefundKind.Withdrawal, estimate.PaidGross, estimate.Compensation, refund.Amount, estimate.Currency)),
                row.Id,
                cancellationToken);
        }

        await store.UpdateWithdrawalAsync(row, cancellationToken);
        await AuditAsync(notice, row, cancellationToken);
        return new WithdrawalProcessResult(row, WithdrawalProcessOutcome.Processed, estimate.Currency);
    }

    private async Task<WithdrawalProcessResult> RejectAsync(
        Subscription subscription, WithdrawalNotice notice, WithdrawalEstimate estimate, CancellationToken cancellationToken)
    {
        var row = NewRow(notice, subscription.Id, subscription.UserId, WithdrawalStatus.Rejected);
        row.CalculationJson = CalculationJson(subscription, estimate, notice.ReceivedAtUtc);
        await store.AddWithdrawalAsync(row, cancellationToken);

        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (account is not null
            && await TrySendAsync(
                WithdrawalReceivedEmail.Create(account.Email, account.PreferredLanguage ?? notice.Language, Acknowledgement(subscription, row, estimate)),
                row.Id,
                cancellationToken))
        {
            row.AckSentAt = timeProvider.GetUtcNow().UtcDateTime;
            await store.UpdateWithdrawalAsync(row, cancellationToken);
        }

        await AuditAsync(notice, row, cancellationToken);
        return new WithdrawalProcessResult(row, WithdrawalProcessOutcome.Rejected, estimate.Currency);
    }

    private sealed record RefundStep(bool Issued, bool Failed, decimal Amount);

    private async Task<RefundStep> RefundAsync(
        Subscription subscription, WithdrawalEstimate estimate, WithdrawalNotice notice, DateTime now, CancellationToken cancellationToken)
    {
        var payment = estimate.Payment!;

        // Resume: a withdrawal refund already reserved for this payment (not failed) is reused, never doubled.
        var refund = (await store.ListRefundsForPaymentAsync(payment.Id, cancellationToken))
            .FirstOrDefault(r => r.Kind == RefundKind.Withdrawal && r.Status != RefundStatus.Failed);
        if (refund is { Status: RefundStatus.Succeeded })
        {
            return new RefundStep(Issued: false, Failed: false, refund.Amount);
        }

        if (refund is null)
        {
            if (estimate.Refund <= 0m)
            {
                return new RefundStep(Issued: false, Failed: false, 0m); // fully compensated, or already refunded by an admin
            }

            if (payment.ProviderPaymentRef is null)
            {
                LogNoPaymentRef(logger, subscription.Id);
                return new RefundStep(Issued: false, Failed: true, estimate.Refund);
            }

            var reservation = await store.ReserveRefundAsync(NewRefund(payment.Id, estimate.Refund, notice, now), cancellationToken);
            if (reservation.Outcome == RefundReservationOutcome.ExceedsRemaining && reservation.Remaining > 0m)
            {
                // Something else was refunded meanwhile: refund what is left.
                reservation = await store.ReserveRefundAsync(NewRefund(payment.Id, reservation.Remaining, notice, now), cancellationToken);
            }

            if (reservation.Outcome != RefundReservationOutcome.Reserved || reservation.Refund is null)
            {
                return new RefundStep(Issued: false, Failed: false, 0m);
            }

            refund = reservation.Refund;
        }

        try
        {
            var result = await gateway.RefundAsync(payment.ProviderPaymentRef!, refund.Amount, payment.Currency, refund.Id, cancellationToken);
            var completedAt = result.Status is RefundStatus.Succeeded or RefundStatus.Failed ? timeProvider.GetUtcNow().UtcDateTime : (DateTime?)null;
            _ = await store.SetRefundStatusAsync(refund.Id, result.Status, result.ProviderRefundId, completedAt, cancellationToken);
            return result.Status == RefundStatus.Failed
                ? new RefundStep(Issued: false, Failed: true, refund.Amount)
                : new RefundStep(Issued: true, Failed: false, refund.Amount);
        }
        catch (PaymentProviderException ex)
        {
            // The reservation stays Pending: the next attempt reuses it (same idempotency key at the provider).
            LogRefundFailed(logger, ex, subscription.Id);
            return new RefundStep(Issued: false, Failed: true, refund.Amount);
        }
    }

    private static Refund NewRefund(Guid paymentId, decimal amount, WithdrawalNotice notice, DateTime now) => new()
    {
        Id = Guid.CreateVersion7(),
        PaymentId = paymentId,
        Kind = RefundKind.Withdrawal,
        Amount = amount,
        Reason = "Statutory withdrawal (" + notice.Channel + ")",
        InitiatedBy = notice.Channel == WithdrawalChannel.AdminRecorded ? notice.ActorId : null,
        Status = RefundStatus.Pending,
        CreatedAt = now,
    };

    /// <summary>
    /// Ends the provider subscription at once. False when the provider call failed, unless the subscription is over there
    /// already (an earlier attempt cancelled it and then stopped; the provider refuses to cancel it a second time). A resumed
    /// notice comes here again although the row is Withdrawn: the row becomes Withdrawn also when this call fails, and a
    /// subscription left running at the provider would go on charging.
    /// </summary>
    private async Task<bool> CancelAtProviderAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        if (subscription.RenewalMode != RenewalMode.AutoRenew || subscription.ProviderSubscriptionId is not { } providerId)
        {
            return true;
        }

        try
        {
            _ = await gateway.CancelNowAsync(providerId, cancellationToken);
            return true;
        }
        catch (PaymentProviderException ex)
        {
            if (await IsOverAtProviderAsync(providerId, cancellationToken))
            {
                return true;
            }

            LogCancelFailed(logger, ex, subscription.Id);
            return false;
        }
    }

    private async Task<bool> IsOverAtProviderAsync(string providerId, CancellationToken cancellationToken)
    {
        try
        {
            return await gateway.GetSubscriptionAsync(providerId, cancellationToken) is { Status: ProviderSubscriptionStatus.Ended };
        }
        catch (PaymentProviderException)
        {
            return false; // the provider does not answer: the failed cancel stands
        }
    }

    private async Task MarkWithdrawnAsync(Subscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        if (subscription.Status != SubscriptionStatus.Withdrawn)
        {
            subscription.Status = SubscriptionStatus.Withdrawn;
            subscription.CanceledAt ??= now;
            _ = BillingPlans.ClearPaymentFailure(subscription);
            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
        }
    }

    private async Task EndSessionsAsync(Guid userId, WithdrawalNotice notice, DateTime now, CancellationToken cancellationToken)
    {
        if (notice.Channel == WithdrawalChannel.Account && notice.ActorId == userId)
        {
            // The current session continues: the web app refreshes it, so the new token carries the User level.
            var families = await refreshTokens.RevokeOtherSessionsAsync(userId, notice.ActorSessionId, cancellationToken);
            foreach (var family in families)
            {
                sessions.End(family, now);
            }

            return;
        }

        _ = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, userId, now, cancellationToken);
    }

    private WithdrawalRequest NewRow(WithdrawalNotice notice, Guid? subscriptionId, Guid? userId, WithdrawalStatus status) => new()
    {
        Id = Guid.CreateVersion7(),
        SubscriptionId = subscriptionId,
        UserId = userId,
        Channel = notice.Channel,
        ReceivedAt = notice.ReceivedAtUtc,
        Name = Truncate(notice.Name, 100),
        Email = Truncate(notice.Email, 254),
        ContractRef = Truncate(notice.ContractRef, 64),
        Status = status,
    };

    private WithdrawalAcknowledgement Acknowledgement(Subscription subscription, WithdrawalRequest row, WithdrawalEstimate estimate)
    {
        string? reason = null;
        if (row.Status == WithdrawalStatus.Rejected)
        {
            reason = estimate.IneligibleReason;
        }

        return new WithdrawalAcknowledgement(
            BillingPlans.ContractRef(subscription.Id),
            row.ReceivedAt,
            row.Status,
            row.RefundAmount,
            estimate.Currency,
            row.RefundDueBy,
            estimate.Deadline,
            reason,
            subscription.PaymentMethodType == PaymentMethodType.Klarna,
            options.Withdrawal.ResolveTimeZone());
    }

    private string CalculationJson(Subscription subscription, WithdrawalEstimate e, DateTime noticeAt) =>
        JsonSerializer.Serialize(
            new
            {
                rule = "crd-art-14-3",
                noticeAt = Utc.From(noticeAt),
                deadline = Utc.From(e.Deadline),
                eligible = e.Eligible,
                ineligibleReason = e.IneligibleReason,
                noPayment = e.NoPayment,
                paymentId = e.Payment?.Id,
                paidGross = e.PaidGross,
                remainingBefore = e.Remaining,
                currency = e.Currency,
                periodStart = Utc.From(e.Payment?.PeriodStart),
                periodEnd = Utc.From(e.Payment?.PeriodEnd),
                serviceStartedAt = Utc.From(subscription.ServiceStartedAt),
                serviceStartsAt = Utc.From(subscription.ServiceStartsAt),
                gates = e.Gates,
                gatesAllPass = e.Gates.AllPass,
                calculated = e.Calculation is { } c ? new { c.Fraction, c.Compensation, c.Refund } : null,
                compensationApplied = e.Compensation,
                refund = e.Refund,
                startNowDefaultTicked = options.Withdrawal.StartNowDefaultTicked,
            },
            Json);

    private async Task<bool> TrySendAsync(EmailMessage message, Guid withdrawalId, CancellationToken cancellationToken)
    {
        try
        {
            await email.SendAsync(message, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEmailFailed(logger, ex, withdrawalId);
            return false;
        }
    }

    private Task AuditAsync(WithdrawalNotice notice, WithdrawalRequest row, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            new AuditEntry(
                notice.ActorId,
                AuditActions.BillingWithdrawalReceived,
                "WithdrawalRequest",
                row.Id.ToString(),
                notice.ActorIp,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["subscriptionId"] = row.SubscriptionId,
                    ["userId"] = row.UserId,
                    ["channel"] = JsonNamingPolicy.CamelCase.ConvertName(row.Channel.ToString()),
                    ["status"] = JsonNamingPolicy.CamelCase.ConvertName(row.Status.ToString()),
                    ["receivedAt"] = Utc.From(row.ReceivedAt),
                    ["refund"] = row.RefundAmount,
                    ["compensation"] = row.CompensationAmount,
                })),
            cancellationToken);

    private static string? Truncate(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Withdrawal refund failed at the provider for subscription {SubscriptionId}; left Received for the admin queue")]
    private static partial void LogRefundFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Withdrawal: cancelling subscription {SubscriptionId} at the provider failed; left Received for the admin queue")]
    private static partial void LogCancelFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Withdrawal: the initial payment of subscription {SubscriptionId} has no provider reference; refund by hand")]
    private static partial void LogNoPaymentRef(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Withdrawal e-mail failed for request {WithdrawalId}")]
    private static partial void LogEmailFailed(ILogger logger, Exception exception, Guid withdrawalId);
}
