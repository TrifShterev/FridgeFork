using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

// ---------------------------------------------------------------------------------------------------------- DTOs

/// <summary>A user's billing records for the admin panel (<c>GET /api/v1/admin/users/{id}/billing</c>).</summary>
/// <param name="UserId">The account.</param>
/// <param name="HasCurrentSubscription">
/// The plan is managed by a subscription: the role change answers 409 <c>plan-managed-by-subscription</c>. Also true for up to
/// an hour after a prepaid trial ended unpaid (shown as <c>ended</c>), until the billing job has closed it.
/// </param>
/// <param name="Subscriptions">Every subscription, newest first.</param>
/// <param name="Payments">Every payment, newest first.</param>
/// <param name="Refunds">Every refund, newest first.</param>
/// <param name="Consents">The "start now" consent of each subscription (stored IP and user agent included).</param>
/// <param name="Withdrawals">Every withdrawal notice matched to the account, newest first.</param>
public sealed record AdminUserBillingDto(
    Guid UserId,
    bool HasCurrentSubscription,
    IReadOnlyList<AdminSubscriptionDto> Subscriptions,
    IReadOnlyList<AdminPaymentDto> Payments,
    IReadOnlyList<AdminRefundDto> Refunds,
    IReadOnlyList<AdminConsentDto> Consents,
    IReadOnlyList<AdminWithdrawalDto> Withdrawals);

/// <summary>A subscription with its provider ids.</summary>
/// <param name="Subscription">What the user sees (flags as of now).</param>
/// <param name="Provider"><c>stripe</c> or <c>fake</c>.</param>
/// <param name="ProviderCustomerId">Provider customer id, or null.</param>
/// <param name="ProviderSubscriptionId">Provider subscription id (null for prepaid).</param>
/// <param name="ProviderCheckoutId">Checkout session id, or null.</param>
public sealed record AdminSubscriptionDto(
    SubscriptionDto Subscription,
    PaymentProvider Provider,
    string? ProviderCustomerId,
    string? ProviderSubscriptionId,
    string? ProviderCheckoutId);

/// <summary>A payment with its provider references and what can still be refunded.</summary>
/// <param name="Payment">The payment.</param>
/// <param name="ProviderInvoiceId">Invoice (prepaid: payment intent) id, or null.</param>
/// <param name="ProviderPaymentRef">The payment reference refunds go against, or null (not refundable here).</param>
/// <param name="Remaining">What is left to refund: total − refunded (and pending).</param>
public sealed record AdminPaymentDto(SubscriptionPaymentDto Payment, string? ProviderInvoiceId, string? ProviderPaymentRef, decimal Remaining);

/// <summary>A refund with who issued it and why.</summary>
/// <param name="Refund">The refund.</param>
/// <param name="Reason">The reason given, or null.</param>
/// <param name="InitiatedBy">The admin who issued it; null for the customer's own withdrawal or one made at the provider.</param>
/// <param name="ProviderRefundId">Provider refund id, or null.</param>
public sealed record AdminRefundDto(SubscriptionRefundDto Refund, string? Reason, Guid? InitiatedBy, string? ProviderRefundId);

/// <summary>A stored "start now" consent (the evidence of the request; append-only).</summary>
/// <param name="Id">Consent id.</param>
/// <param name="SubscriptionId">Linked subscription, or null.</param>
/// <param name="CheckoutId">Checkout session id, or null.</param>
/// <param name="Ticked">The box's state at Pay.</param>
/// <param name="InitiallyTicked">The box's default when shown (pre-ticked = not an express request).</param>
/// <param name="ConsentedAt">When (UTC).</param>
/// <param name="WordingVersion">The wording version.</param>
/// <param name="WordingTextHash">SHA-256 of the exact text shown.</param>
/// <param name="Language">The text's language.</param>
/// <param name="Plan">The plan bought.</param>
/// <param name="QuotedGross">The quoted total.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="Ip">The buyer's IP (null after an account erase).</param>
/// <param name="UserAgent">The buyer's user agent (null after an erase).</param>
/// <param name="ConfirmationSentAt">When the durable confirmation went out (UTC), or null.</param>
public sealed record AdminConsentDto(
    Guid Id,
    Guid? SubscriptionId,
    string? CheckoutId,
    bool Ticked,
    bool InitiallyTicked,
    DateTimeOffset ConsentedAt,
    string WordingVersion,
    string WordingTextHash,
    Language Language,
    PlanChoice Plan,
    decimal QuotedGross,
    string Currency,
    string? Ip,
    string? UserAgent,
    DateTimeOffset? ConfirmationSentAt);

/// <summary>A withdrawal notice as the admin sees it.</summary>
/// <param name="Id">Request id.</param>
/// <param name="SubscriptionId">Matched subscription, or null (unmatched).</param>
/// <param name="UserId">Matched account, or null.</param>
/// <param name="Channel"><c>account</c>, <c>publicForm</c> or <c>adminRecorded</c>.</param>
/// <param name="Status"><c>received</c> (refund not done), <c>refunded</c>, <c>noPayment</c>, <c>unmatched</c>, <c>rejected</c>.</param>
/// <param name="ReceivedAt">Date and time of receipt (UTC).</param>
/// <param name="Name">The name given (public form / recorded), or null.</param>
/// <param name="Email">The e-mail given, or null.</param>
/// <param name="ContractRef">The reference given, or null.</param>
/// <param name="CompensationAmount">The deduction, or null.</param>
/// <param name="RefundAmount">The refund, or null.</param>
/// <param name="AckSentAt">When the acknowledgement went out (UTC), or null.</param>
/// <param name="RefundDueBy">Refund deadline (UTC), or null.</param>
/// <param name="Overdue">Still <c>received</c> after <paramref name="RefundDueBy"/>: act now.</param>
/// <param name="CalculationJson">The calculation inputs and every rule gate's outcome (JSON text), or null.</param>
public sealed record AdminWithdrawalDto(
    Guid Id,
    Guid? SubscriptionId,
    Guid? UserId,
    WithdrawalChannel Channel,
    WithdrawalStatus Status,
    DateTimeOffset ReceivedAt,
    string? Name,
    string? Email,
    string? ContractRef,
    decimal? CompensationAmount,
    decimal? RefundAmount,
    DateTimeOffset? AckSentAt,
    DateTimeOffset? RefundDueBy,
    bool Overdue,
    string? CalculationJson);

/// <summary>A page of the withdrawal queue.</summary>
public sealed record WithdrawalQueueDto(IReadOnlyList<AdminWithdrawalDto> Items, int TotalCount, int Page, int PageSize);

/// <summary>The kinds of refund an admin issues (withdrawal refunds come from the withdrawal flow only). On the wire: <c>serviceDefect</c>, <c>goodwill</c>.</summary>
public enum AdminRefundKind
{
    /// <summary>Price reduction or termination for a service defect (Directive 2019/770 art. 14).</summary>
    ServiceDefect = 0,

    /// <summary>A voluntary refund.</summary>
    Goodwill = 1,
}

/// <summary>An admin refund (<c>POST /api/v1/admin/users/{id}/refunds</c>).</summary>
/// <param name="PaymentId">The payment (must belong to the user in the URL).</param>
/// <param name="Kind"><c>serviceDefect</c> or <c>goodwill</c>.</param>
/// <param name="Amount">Up to what is left of the payment, 2 decimals; null = everything that is left.</param>
/// <param name="Reason">Why (1–500 characters; stored and audited, not e-mailed).</param>
/// <param name="EndAccess">Also end the subscription now and take the paid plan away (termination).</param>
/// <param name="RequestId">Chosen by the client and sent again unchanged when the same request is repeated; a repeat never refunds twice.</param>
public sealed record IssueRefundRequest(
    Guid PaymentId, AdminRefundKind Kind, decimal? Amount, string Reason, bool EndAccess, Guid? RequestId = null);

/// <summary>The refund command: the user from the URL (checked) and the body.</summary>
public sealed record IssueRefundCommand(Guid UserId, IssueRefundRequest Body);

/// <summary>Rules for <see cref="IssueRefundCommand"/>.</summary>
public sealed class IssueRefundCommandValidator : AbstractValidator<IssueRefundCommand>
{
    public IssueRefundCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty().OverridePropertyName("id");
        RuleFor(c => c.Body).NotNull().OverridePropertyName("body");
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body.PaymentId).NotEmpty().OverridePropertyName("paymentId");
            RuleFor(c => c.Body.Kind).IsInEnum().OverridePropertyName("kind");
            RuleFor(c => c.Body.Amount)
                .Must(a => a is null || (a > 0m && a <= 1_000_000m && decimal.Round(a.Value, 2) == a.Value))
                .WithMessage("'amount' must be above 0 with at most 2 decimals.")
                .OverridePropertyName("amount");
            RuleFor(c => c.Body.Reason).NotEmpty().MaximumLength(500).OverridePropertyName("reason");
            RuleFor(c => c.Body.RequestId)
                .Must(id => id != Guid.Empty)
                .WithMessage("'requestId' must not be empty.")
                .OverridePropertyName("requestId");
        });
    }
}

/// <summary>The result of an admin refund.</summary>
/// <param name="Refund">The refund (<c>pending</c> until the provider confirms; <c>failed</c>: nothing was refunded).</param>
/// <param name="Remaining">What is still refundable of the payment.</param>
/// <param name="AccessEnded">The subscription was ended and the plan removed.</param>
public sealed record IssueRefundResponse(AdminRefundDto Refund, decimal Remaining, bool AccessEnded);

/// <summary>A withdrawal received by e-mail or post (<c>POST /api/v1/admin/withdrawals</c>).</summary>
/// <param name="UserId">The account, when known.</param>
/// <param name="ContractRef">The contract reference (the subscription id), when given.</param>
/// <param name="Name">The sender's name (max 100), or null.</param>
/// <param name="Email">The sender's e-mail (max 254), or null.</param>
/// <param name="ReceivedAt">When the notice was received (not in the future): the withdrawal period is checked against it.</param>
public sealed record RecordWithdrawalRequest(Guid? UserId, string? ContractRef, string? Name, string? Email, DateTimeOffset ReceivedAt)
{
    public override string ToString() => "RecordWithdrawalRequest { }";
}

/// <summary>Rules for <see cref="RecordWithdrawalRequest"/>.</summary>
public sealed class RecordWithdrawalRequestValidator : AbstractValidator<RecordWithdrawalRequest>
{
    public RecordWithdrawalRequestValidator()
    {
        RuleFor(r => r).Must(r => r.UserId is not null || !string.IsNullOrWhiteSpace(r.ContractRef))
            .WithMessage("Give 'userId' or 'contractRef'.").OverridePropertyName("contractRef");
        RuleFor(r => r.ContractRef).MaximumLength(64).PlainTextLine();
        RuleFor(r => r.Name).MaximumLength(100).PlainTextLine();
        RuleFor(r => r.Email).MaximumLength(254).EmailAddress().PlainTextLine().When(r => !string.IsNullOrEmpty(r.Email));
        RuleFor(r => r.ReceivedAt).NotEmpty();
    }
}

/// <summary>The withdrawal queue query (<c>GET /api/v1/admin/withdrawals</c>).</summary>
/// <param name="OverdueOnly">Only requests past their refund deadline.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1..100.</param>
public sealed record WithdrawalQueueRequest(bool OverdueOnly = false, int Page = 1, int PageSize = 25);

/// <summary>Rules for <see cref="WithdrawalQueueRequest"/>.</summary>
public sealed class WithdrawalQueueRequestValidator : AbstractValidator<WithdrawalQueueRequest>
{
    public WithdrawalQueueRequestValidator()
    {
        RuleFor(r => r.Page).InclusiveBetween(1, 10_000);
        RuleFor(r => r.PageSize).InclusiveBetween(1, 100);
    }
}

/// <summary>The billing view's user id (<c>GET /admin/users/{id}/billing</c>).</summary>
public sealed record AdminUserBillingQuery(Guid UserId);

/// <summary>Rules for <see cref="AdminUserBillingQuery"/>.</summary>
public sealed class AdminUserBillingQueryValidator : AbstractValidator<AdminUserBillingQuery>
{
    public AdminUserBillingQueryValidator()
    {
        RuleFor(q => q.UserId).NotEmpty().OverridePropertyName("id");
    }
}

internal static class AdminBillingMapping
{
    public static AdminWithdrawalDto ToDto(WithdrawalRequest w, DateTime now) => new(
        w.Id,
        w.SubscriptionId,
        w.UserId,
        w.Channel,
        w.Status,
        Utc.From(w.ReceivedAt),
        w.Name,
        w.Email,
        w.ContractRef,
        w.CompensationAmount,
        w.RefundAmount,
        Utc.From(w.AckSentAt),
        Utc.From(w.RefundDueBy),
        w.Status == WithdrawalStatus.Received && w.RefundDueBy is { } due && due < now,
        w.CalculationJson);

    public static AdminRefundDto ToDto(Refund r, string currency) =>
        new(SubscriptionMapping.ToDto(r, currency), r.Reason, r.InitiatedBy, r.ProviderRefundId);

    public static AdminConsentDto ToDto(ImmediateStartConsent c) => new(
        c.Id,
        c.SubscriptionId,
        c.CheckoutId,
        c.Ticked,
        c.InitiallyTicked,
        Utc.From(c.ConsentedAt),
        c.WordingVersion,
        c.WordingTextHash,
        c.Language,
        BillingPlans.ChoiceOf(c.Tier, c.Period),
        c.QuotedGross,
        c.Currency,
        c.Ip,
        c.UserAgent,
        Utc.From(c.ConfirmationSentAt));

    /// <summary>The target account, checked against the actor's reach (403 self / above reach); 404 when unknown.</summary>
    public static async Task<ManagedUser> TargetAsync(IUserAdministration users, ActorContext actor, RoleLevel actorLevel, Guid userId, CancellationToken ct)
    {
        var target = await users.FindAsync(userId, ct) ?? throw new EntityNotFoundException("User", userId.ToString());
        UserManagementRules.EnsureCanManage(actor, actorLevel, target);
        return target;
    }
}

// ---------------------------------------------------------------------------------------------------------- Handlers

/// <summary>
/// Use case: a user's subscriptions, payments, refunds, consents and withdrawals (Admin and above, signed in with 2FA;
/// the same reach as user management). 404 unknown user. Audited (<c>billing.viewed</c>).
/// </summary>
public sealed class GetUserBillingHandler(
    IBillingStore store,
    IUserAdministration users,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AdminUserBillingDto> HandleAsync(AdminUserBillingQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (actor, level) = caller.RequireUserManager();
        _ = await AdminBillingMapping.TargetAsync(users, actor, level, query.UserId, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var subscriptions = await store.ListSubscriptionsAsync(query.UserId, cancellationToken);
        var payments = await store.ListPaymentsForUserAsync(query.UserId, cancellationToken);
        var refunds = await store.ListRefundsForUserAsync(query.UserId, cancellationToken);
        var withdrawals = await store.ListWithdrawalsForUserAsync(query.UserId, cancellationToken);
        var currencyByPayment = payments.ToDictionary(p => p.Id, p => p.Currency);

        var subscriptionDtos = new List<AdminSubscriptionDto>(subscriptions.Count);
        var consents = new List<AdminConsentDto>();
        foreach (var s in subscriptions)
        {
            var pending = SubscriptionMapping.HasWithdrawal(withdrawals.Where(w => w.SubscriptionId == s.Id));
            subscriptionDtos.Add(new AdminSubscriptionDto(
                SubscriptionMapping.ToDto(s, now, pending, SubscriptionMapping.InitialPaymentOf(s, payments)),
                s.Provider,
                s.ProviderCustomerId,
                s.ProviderSubscriptionId,
                s.ProviderCheckoutId));
            if (await store.FindConsentForSubscriptionAsync(s.Id, cancellationToken) is { } consent)
            {
                consents.Add(AdminBillingMapping.ToDto(consent));
            }
        }

        await audit.WriteAsync(
            new AuditEntry(actor.ActorId, AuditActions.BillingViewed, "User", query.UserId.ToString(), actor.Ip),
            cancellationToken);

        // The rule of the role change (ChangeUserRoleHandler), not the status shown: a prepaid trial that ended unpaid blocks it
        // until the billing job has recorded the end and taken the plan away, or that job would undo the new role.
        var current = subscriptions.FirstOrDefault(s => BillingPlans.IsRunning(s.Status));
        return new AdminUserBillingDto(
            query.UserId,
            current is not null && !PrepaidYears.IsOver(current, now),
            subscriptionDtos,
            [.. payments.Select(p => new AdminPaymentDto(SubscriptionMapping.ToDto(p), p.ProviderInvoiceId, p.ProviderPaymentRef, Math.Max(0m, p.AmountGross - p.RefundedAmount)))],
            [.. refunds.Select(r => AdminBillingMapping.ToDto(r, currencyByPayment.GetValueOrDefault(r.PaymentId, "EUR")))],
            consents,
            [.. withdrawals.Select(w => AdminBillingMapping.ToDto(w, now))]);
    }
}

/// <summary>
/// Use case: an admin refunds a payment for a service defect or as goodwill (Admin+, 2FA; the user-management reach).
/// The payment must belong to the user in the URL (404 otherwise: ids in URLs are never trusted). Amount: up to what is
/// left (null = all of it; more → 409 <c>refund-exceeds-remaining</c> with <c>remaining</c>); a payment without a provider
/// reference → 409 <c>payment-not-refundable</c>. Reserved under a row lock, then refunded at the provider (502 on a
/// provider failure; the reservation is released). <c>endAccess</c> also ends the running subscription now (provider cancel,
/// status Ended), takes the paid plan away and ends every session. The customer gets <see cref="RefundIssuedEmail"/>. Audited
/// (<c>billing.refund-issued</c>).
/// <para>
/// <b>The same request again</b> finishes the refund of the first one and never makes a second one. A refund the provider has not
/// confirmed is asked for again with the same idempotency key; one that has its provider id (from the answer or from the
/// provider's event) is taken as it is; then comes what is still missing: the end of the access, the e-mail, the audit row. Two
/// things tell that a request is a repeat:
/// <list type="bullet">
/// <item><see cref="IssueRefundRequest.RequestId"/>, which is the refund's id. It also finds a refund that was finished while its
/// answer never reached the browser. When that refund failed, the next try gets an id derived from it, so the same request id
/// leads to the refund that replaced it. An id of a refund with another payment, kind or amount counts as none.</item>
/// <item>Without such an id: the audit row is the last step, so a refund (same payment, kind and amount) without one was never
/// answered. The outcome at the provider is unknown (<see cref="PaymentProviderUnreachableException"/>, also 502; the refund may
/// have gone out and stays Pending), or a later step failed. Once the audit row is there, the same request is a new, deliberate
/// refund.</item>
/// </list>
/// </para>
/// <para>
/// With <c>endAccess</c> the whole work, provider calls included, runs under the customer lock (<see cref="SubscriptionWrites"/>).
/// It is the one exception to "no provider call under the lock": a lock that fails after the refund would ask for a second
/// one. So 503 <c>billing-busy</c> means that nothing has happened. Without <c>endAccess</c> no subscription is written and no
/// lock is taken.
/// </para>
/// </summary>
public sealed partial class IssueRefundHandler(
    IBillingStore store,
    SubscriptionWrites writes,
    IPaymentGateway gateway,
    IUserAdministration users,
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    SubscriptionAccess access,
    IAuditLogWriter audit,
    BillingAudit earlierAudits,
    IEmailSender email,
    ICurrentUser caller,
    TimeProvider timeProvider,
    ILogger<IssueRefundHandler> logger)
{
    /// <summary>
    /// How old a refund without an audit row may be to count as unanswered. Shorter than the 31 days <see cref="BillingAudit"/>
    /// looks back, so the audit row of a refund this young is always found.
    /// </summary>
    private static readonly TimeSpan UnansweredFor = TimeSpan.FromDays(30);

    /// <summary>The target type of the refund's audit row.</summary>
    private const string RefundTarget = "Refund";

    /// <summary>The provider's times have whole seconds and come from another clock.</summary>
    private static readonly TimeSpan ProviderClockTolerance = TimeSpan.FromMinutes(1);

    public async Task<IssueRefundResponse> HandleAsync(IssueRefundCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (actor, level) = caller.RequireUserManager();
        _ = await AdminBillingMapping.TargetAsync(users, actor, level, command.UserId, cancellationToken);
        var body = command.Body;

        var payment = await store.GetPaymentAsync(body.PaymentId, cancellationToken);
        var subscription = payment is null ? null : await store.GetSubscriptionAsync(payment.SubscriptionId, cancellationToken);
        if (payment is null || subscription is null || subscription.UserId != command.UserId)
        {
            throw new EntityNotFoundException("Payment", body.PaymentId.ToString());
        }

        if (payment.ProviderPaymentRef is null)
        {
            throw new StateConflictException(BillingProblemCodes.PaymentNotRefundable, "This payment has no provider reference to refund against.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var kind = body.Kind == AdminRefundKind.ServiceDefect ? RefundKind.ServiceDefect : RefundKind.Goodwill;
        var (refund, accessEnded) = body.EndAccess
            ? await writes.WithCurrentAsync(
                subscription,
                async (current, ct) =>
                {
                    var given = await RefundAsync(await store.GetPaymentAsync(payment.Id, ct) ?? payment, kind, body, actor.ActorId, now, ct);
                    return (given, await EndSubscriptionAsync(current, given, now, ct));
                },
                cancellationToken)
            : (await RefundAsync(payment, kind, body, actor.ActorId, now, cancellationToken), false);
        if (accessEnded)
        {
            _ = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, subscription.UserId, now, cancellationToken);
        }

        var after = await store.GetPaymentAsync(payment.Id, cancellationToken);
        var response = new IssueRefundResponse(
            AdminBillingMapping.ToDto(refund, payment.Currency),
            after is null ? 0m : Math.Max(0m, after.AmountGross - after.RefundedAmount),
            accessEnded);
        if (await IsAuditedAsync(refund, cancellationToken))
        {
            return response; // finished before, only its answer was lost: no second e-mail and no second audit row
        }

        if (refund.Status != RefundStatus.Failed && await accounts.FindByIdAsync(subscription.UserId, cancellationToken) is { } account)
        {
            try
            {
                await email.SendAsync(
                    RefundIssuedEmail.Create(
                        account.Email,
                        account.PreferredLanguage ?? Language.En,
                        new RefundNotice(BillingPlans.ContractRef(subscription.Id), kind, payment.AmountGross, 0m, refund.Amount, payment.Currency)),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogEmailFailed(logger, ex, refund.Id);
            }
        }

        // Last: from here on the same request without an id is a new refund, so nothing that can fail may follow.
        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.BillingRefundIssued,
                RefundTarget,
                refund.Id.ToString(),
                actor.Ip,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["userId"] = command.UserId,
                    ["paymentId"] = payment.Id,
                    ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(kind.ToString()),
                    ["amount"] = refund.Amount,
                    ["status"] = JsonNamingPolicy.CamelCase.ConvertName(refund.Status.ToString()),
                    ["endAccess"] = accessEnded,
                    ["reason"] = refund.Reason,
                })),
            cancellationToken);
        return response;
    }

    /// <summary>
    /// Reserves the refund and makes it at the provider, or goes on with the one of an earlier, equal request. The provider is
    /// asked only while it has not confirmed the refund.
    /// </summary>
    private async Task<Refund> RefundAsync(
        SubscriptionPayment payment, RefundKind kind, IssueRefundRequest body, Guid actorId, DateTime now, CancellationToken cancellationToken)
    {
        var (named, freeId) = await FollowRequestIdAsync(body.RequestId, payment, kind, body.Amount, cancellationToken);
        var refund = named
            ?? await FindUnansweredAsync(payment, kind, body.Amount, now, cancellationToken)
            ?? await ReserveAsync(freeId, payment, kind, body, actorId, now, cancellationToken);
        if (!IsUnconfirmed(refund))
        {
            return refund;
        }

        GatewayRefund result;
        try
        {
            result = await gateway.RefundAsync(payment.ProviderPaymentRef!, refund.Amount, payment.Currency, refund.Id, cancellationToken);
        }
        catch (PaymentProviderException ex) when (ex is not PaymentProviderUnreachableException)
        {
            // Not when the same refund got its answer meanwhile (a parallel request, a webhook): then the money is on its way.
            if (await store.GetRefundAsync(refund.Id, CancellationToken.None) is { } stored && IsUnconfirmed(stored))
            {
                _ = await store.SetRefundStatusAsync(refund.Id, RefundStatus.Failed, null, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
            }

            throw;
        }

        var completedAt = result.Status is RefundStatus.Succeeded or RefundStatus.Failed ? timeProvider.GetUtcNow().UtcDateTime : (DateTime?)null;
        return await store.SetRefundStatusAsync(refund.Id, result.Status, result.ProviderRefundId, completedAt, cancellationToken) ?? refund;
    }

    /// <summary>
    /// Where the request id leads: to the refund of an earlier try, or to the free id for a new one. Both are null without a
    /// request id, and when the id belongs to another refund. A failed refund needs a new id, because for the old one the provider
    /// only repeats its old answer; <see cref="IdAfter"/> leads from one try to the next.
    /// </summary>
    private async Task<(Refund? Named, Guid? FreeId)> FollowRequestIdAsync(
        Guid? requestId, SubscriptionPayment payment, RefundKind kind, decimal? amount, CancellationToken cancellationToken)
    {
        if (requestId is not { } id)
        {
            return (null, null);
        }

        while (await store.GetRefundAsync(id, cancellationToken) is { } refund)
        {
            if (!IsAskedFor(refund, payment, kind, amount))
            {
                return (null, null);
            }

            if (refund.Status != RefundStatus.Failed)
            {
                return (refund, null);
            }

            id = IdAfter(id);
        }

        return (null, id);
    }

    /// <summary>The id of the refund that replaces a failed one: always the same, so every repeat of the request finds it.</summary>
    private static Guid IdAfter(Guid failed) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"refund-after:{failed:N}")).AsSpan(0, 16));

    /// <summary>
    /// The newest admin refund that an earlier, equal request (payment, kind, amount) left unanswered, or null. "All that is
    /// left" names no amount: with something left it is a new refund of the rest; with nothing left the refund that took the
    /// rest is meant.
    /// </summary>
    private async Task<Refund?> FindUnansweredAsync(
        SubscriptionPayment payment, RefundKind kind, decimal? amount, DateTime now, CancellationToken cancellationToken)
    {
        if (amount is null && Remaining(payment) > 0m)
        {
            return null;
        }

        foreach (var refund in await store.ListRefundsForPaymentAsync(payment.Id, cancellationToken))
        {
            if (refund.Status != RefundStatus.Failed && IsAskedFor(refund, payment, kind, amount)
                && await IsUnansweredAsync(refund, now, cancellationToken))
            {
                return refund;
            }
        }

        return null;
    }

    /// <summary>An admin's refund for this payment, kind and (when the request names one) amount.</summary>
    private static bool IsAskedFor(Refund refund, SubscriptionPayment payment, RefundKind kind, decimal? amount) =>
        refund.PaymentId == payment.Id && refund.Kind == kind && refund.InitiatedBy is not null
        && (amount is null || refund.Amount == amount);

    /// <summary>The provider has not confirmed the refund, or the request stopped before its last step, the audit row.</summary>
    private async Task<bool> IsUnansweredAsync(Refund refund, DateTime now, CancellationToken cancellationToken) =>
        IsUnconfirmed(refund) || (refund.CreatedAt >= now - UnansweredFor && !await IsAuditedAsync(refund, cancellationToken));

    private Task<bool> IsAuditedAsync(Refund refund, CancellationToken cancellationToken) =>
        earlierAudits.ExistsAsync(AuditActions.BillingRefundIssued, RefundTarget, refund.Id.ToString(), cancellationToken);

    /// <summary>Reserved, and neither an answer nor an event of the provider about it has come.</summary>
    private static bool IsUnconfirmed(Refund refund) => refund is { Status: RefundStatus.Pending, ProviderRefundId: null };

    private async Task<Refund> ReserveAsync(
        Guid? id, SubscriptionPayment payment, RefundKind kind, IssueRefundRequest body, Guid actorId, DateTime now, CancellationToken cancellationToken)
    {
        var remaining = Remaining(payment);
        var amount = body.Amount ?? remaining;
        var reservation = amount <= 0m
            ? new RefundReservation(RefundReservationOutcome.ExceedsRemaining, null, remaining)
            : await store.ReserveRefundAsync(
                new Refund
                {
                    Id = id ?? Guid.CreateVersion7(),
                    PaymentId = payment.Id,
                    Kind = kind,
                    Amount = amount,
                    Reason = body.Reason.Trim(),
                    InitiatedBy = actorId,
                    Status = RefundStatus.Pending,
                    CreatedAt = now,
                },
                cancellationToken);
        return reservation.Outcome switch
        {
            RefundReservationOutcome.PaymentNotFound => throw new EntityNotFoundException("Payment", payment.Id.ToString()),
            RefundReservationOutcome.ExceedsRemaining => throw new RefundExceedsRemainingException(reservation.Remaining),
            _ => reservation.Refund!,
        };
    }

    private static decimal Remaining(SubscriptionPayment payment) => Math.Max(0m, payment.AmountGross - payment.RefundedAmount);

    /// <summary>
    /// Ends a running subscription and takes its plan away. False when it was over before <paramref name="refund"/>, judged by its
    /// cancellation time. Called under the customer lock.
    /// </summary>
    private async Task<bool> EndSubscriptionAsync(Subscription subscription, Refund refund, DateTime now, CancellationToken cancellationToken)
    {
        if (!BillingPlans.IsRunning(subscription.Status))
        {
            if (subscription.Status != SubscriptionStatus.Ended || !(subscription.CanceledAt >= refund.CreatedAt - ProviderClockTolerance))
            {
                return false;
            }

            // Ended since this refund began: by an earlier request, or by the provider's event about that request's cancellation.
            // What comes after that save may be missing. A plan that is gone already is not written again.
            await access.RevokeAsync(subscription, "admin-refund", cancellationToken);
            return true;
        }

        var endedAtProvider = subscription.RenewalMode == RenewalMode.AutoRenew && subscription.ProviderSubscriptionId is not null;
        if (endedAtProvider)
        {
            _ = await gateway.CancelNowAsync(subscription.ProviderSubscriptionId!, cancellationToken);
        }

        subscription.Status = SubscriptionStatus.Ended;
        subscription.CanceledAt ??= now;
        _ = BillingPlans.ClearPaymentFailure(subscription);

        // Two saves, and the request can stop between them. With a provider subscription the plan goes first: the provider
        // now reports the end, and that event finishes the job as long as the row is not Ended yet. A prepaid year has no
        // such event, so its row ends first: an account whose contract is over can be corrected by hand in the admin.
        if (endedAtProvider)
        {
            await access.RevokeAsync(subscription, "admin-refund", cancellationToken);
            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
        }
        else
        {
            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
            await access.RevokeAsync(subscription, "admin-refund", cancellationToken);
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refund e-mail failed for refund {RefundId}")]
    private static partial void LogEmailFailed(ILogger logger, Exception exception, Guid refundId);
}

/// <summary>409 <c>refund-exceeds-remaining</c>, with what is left of the payment.</summary>
public sealed class RefundExceedsRemainingException : Exception
{
    public RefundExceedsRemainingException(decimal remaining)
        : base("The refund is more than what is left of the payment.")
    {
        Remaining = remaining;
    }

    public RefundExceedsRemainingException()
        : base("The refund is more than what is left of the payment.")
    {
    }

    public RefundExceedsRemainingException(string message)
        : base(message)
    {
    }

    public RefundExceedsRemainingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>What can still be refunded.</summary>
    public decimal Remaining { get; }
}

/// <summary>
/// Use case: record a withdrawal notice received by e-mail or post (Admin+, 2FA), with the time it was received. Matching:
/// <c>contractRef</c> (the subscription id) first — it must belong to <c>userId</c> when both are given (400 otherwise) —
/// else the user's current (or newest) subscription. Nothing matches: stored <c>Unmatched</c>. The target account must be
/// within the admin's reach (403). Runs the <see cref="WithdrawalProcessor"/> with channel <c>adminRecorded</c> (a late
/// notice is stored <c>Rejected</c> and acknowledged). <c>receivedAt</c> in the future: 400.
/// </summary>
public sealed class RecordWithdrawalHandler(
    IBillingStore store,
    IUserAdministration users,
    WithdrawalProcessor processor,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AdminWithdrawalDto> HandleAsync(RecordWithdrawalRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (actor, level) = caller.RequireUserManager();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var receivedAt = request.ReceivedAt.UtcDateTime;
        if (receivedAt > now.AddMinutes(5))
        {
            throw new ValidationException([new ValidationFailure("receivedAt", "'receivedAt' must not be in the future.")]);
        }

        Subscription? subscription = null;
        if (!string.IsNullOrWhiteSpace(request.ContractRef) && Guid.TryParse(request.ContractRef.Trim(), out var subscriptionId))
        {
            subscription = await store.GetSubscriptionAsync(subscriptionId, cancellationToken);
            if (subscription is not null && request.UserId is { } given && given != subscription.UserId)
            {
                throw new ValidationException([new ValidationFailure("contractRef", "'contractRef' belongs to another account than 'userId'.")]);
            }
        }

        if (subscription is null && request.UserId is { } userId)
        {
            subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken)
                ?? (await store.ListSubscriptionsAsync(userId, cancellationToken)).FirstOrDefault();
        }

        var ownerId = subscription?.UserId ?? request.UserId;
        if (ownerId is { } owner && await users.FindAsync(owner, cancellationToken) is { } target)
        {
            UserManagementRules.EnsureCanManage(actor, level, target);
        }

        var notice = new WithdrawalNotice(
            WithdrawalChannel.AdminRecorded,
            receivedAt,
            actor.ActorId,
            actor.Ip,
            request.Name,
            request.Email,
            request.ContractRef,
            language);
        var result = subscription is null
            ? await processor.RecordUnmatchedAsync(notice, request.UserId, cancellationToken)
            : await processor.ProcessAsync(subscription, notice, cancellationToken);
        return AdminBillingMapping.ToDto(result.Withdrawal, now);
    }
}

/// <summary>
/// Use case: the withdrawal queue — notices that need a person: <c>unmatched</c>, or <c>received</c> with the refund not
/// done (optionally only those past their refund deadline). Oldest first, paged. Admin+ with 2FA. Audited.
/// </summary>
public sealed class ListWithdrawalQueueHandler(IBillingStore store, IAuditLogWriter audit, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<WithdrawalQueueDto> HandleAsync(WithdrawalQueueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (actor, _) = caller.RequireUserManager();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var page = await store.ListWithdrawalQueueAsync(new WithdrawalQueueQuery(now, request.OverdueOnly, request.Page, request.PageSize), cancellationToken);
        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.BillingWithdrawalQueueViewed,
                "WithdrawalQueue",
                "-",
                actor.Ip,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["page"] = request.Page,
                    ["overdueOnly"] = request.OverdueOnly,
                })),
            cancellationToken);
        return new WithdrawalQueueDto([.. page.Items.Select(w => AdminBillingMapping.ToDto(w, now))], page.TotalCount, request.Page, request.PageSize);
    }
}
