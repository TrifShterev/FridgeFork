using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>What withdrawing now would do (<c>GET /api/v1/me/subscription/withdraw/preview</c>): step 1 of the dialog.</summary>
/// <param name="SubscriptionId">The subscription.</param>
/// <param name="ContractRef">Its contract reference.</param>
/// <param name="CanWithdraw">True when "Confirm withdrawal" may be offered.</param>
/// <param name="IneligibleCode">Why not: <c>withdrawal-period-over</c> or <c>withdrawal-not-eligible</c>; null when it can.</param>
/// <param name="AlreadyWithdrawn">A withdrawal of this contract was already received (see <c>GET /me/subscription</c>).</param>
/// <param name="NoPayment">Nothing was charged yet (deferred start): withdrawing just ends it, nothing to refund.</param>
/// <param name="PaidGross">The first payment's total (0 when none).</param>
/// <param name="Compensation">What would be kept for the service already supplied (0 unless the compensation rule applies).</param>
/// <param name="RefundAmount">What would be refunded now.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="CompensationApplied">True when a deduction is made (show the breakdown); false: full refund.</param>
/// <param name="WithdrawalDeadline">The end of the withdrawal period (UTC).</param>
/// <param name="EstimatedAt">The moment the estimate is for (UTC); the real amount is computed at the confirmation.</param>
public sealed record WithdrawalPreviewDto(
    Guid SubscriptionId,
    string ContractRef,
    bool CanWithdraw,
    string? IneligibleCode,
    bool AlreadyWithdrawn,
    bool NoPayment,
    decimal PaidGross,
    decimal Compensation,
    decimal RefundAmount,
    string Currency,
    bool CompensationApplied,
    DateTimeOffset WithdrawalDeadline,
    DateTimeOffset EstimatedAt);

/// <summary>Step 2 of the dialog (<c>POST /api/v1/me/subscription/withdraw</c>).</summary>
/// <param name="Confirm">Must be <c>true</c>: the "Confirm withdrawal" button was pressed.</param>
public sealed record WithdrawMySubscriptionRequest(bool Confirm);

/// <summary>Rules for <see cref="WithdrawMySubscriptionRequest"/>.</summary>
public sealed class WithdrawMySubscriptionRequestValidator : AbstractValidator<WithdrawMySubscriptionRequest>
{
    public WithdrawMySubscriptionRequestValidator()
    {
        RuleFor(r => r.Confirm).Equal(true);
    }
}

/// <summary>The receipt of a withdrawal (shown after "Confirm withdrawal"; the same facts are e-mailed).</summary>
/// <param name="Id">The withdrawal request id.</param>
/// <param name="SubscriptionId">The withdrawn subscription.</param>
/// <param name="ContractRef">Its contract reference.</param>
/// <param name="Channel"><c>account</c>, <c>publicForm</c> or <c>adminRecorded</c>.</param>
/// <param name="Status">
/// <c>refunded</c> (refund sent), <c>noPayment</c> (nothing was charged), <c>received</c> (the refund is being handled by
/// hand: it will be made by <paramref name="RefundDueBy"/>), <c>rejected</c>.
/// </param>
/// <param name="ReceivedAt">The date and time the notice was received (UTC): show it.</param>
/// <param name="CompensationAmount">The deduction for the service supplied, or null (nothing paid).</param>
/// <param name="RefundAmount">The refund, or null (nothing paid).</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="RefundDueBy">The latest refund date (UTC; receipt + 14 days), or null.</param>
/// <param name="AckSentAt">When the acknowledgement e-mail went out (UTC), or null.</param>
/// <param name="AlreadyReceived">True when this contract had been withdrawn before: this is that earlier receipt.</param>
public sealed record WithdrawalReceiptDto(
    Guid Id,
    Guid? SubscriptionId,
    string? ContractRef,
    WithdrawalChannel Channel,
    WithdrawalStatus Status,
    DateTimeOffset ReceivedAt,
    decimal? CompensationAmount,
    decimal? RefundAmount,
    string Currency,
    DateTimeOffset? RefundDueBy,
    DateTimeOffset? AckSentAt,
    bool AlreadyReceived);

/// <summary>The public withdrawal form (<c>POST /api/v1/withdrawals</c>; the model withdrawal form, online).</summary>
/// <param name="Name">The consumer's name (1–100, one line).</param>
/// <param name="Email">The account's e-mail (max 254).</param>
/// <param name="ContractRef">The contract reference from the confirmation e-mail (max 64).</param>
/// <param name="TurnstileToken">The Cloudflare Turnstile widget's token.</param>
public sealed record SubmitPublicWithdrawalRequest(string Name, string Email, string ContractRef, string TurnstileToken)
{
    public override string ToString() => "SubmitPublicWithdrawalRequest { }";
}

/// <summary>Rules for <see cref="SubmitPublicWithdrawalRequest"/>.</summary>
public sealed class SubmitPublicWithdrawalRequestValidator : AbstractValidator<SubmitPublicWithdrawalRequest>
{
    public SubmitPublicWithdrawalRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().MaximumLength(100).PlainTextLine();
        RuleFor(r => r.Email).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(254).EmailAddress().PlainTextLine();
        RuleFor(r => r.ContractRef).NotEmpty().MaximumLength(64).PlainTextLine();
        RuleFor(r => r.TurnstileToken).NotEmpty().MaximumLength(LoginRequestValidator.MaxTurnstileTokenLength);
    }
}

/// <summary>The public form's input with the request language.</summary>
public sealed record SubmitPublicWithdrawalCommand(SubmitPublicWithdrawalRequest Request, Language Language)
{
    public override string ToString() => $"SubmitPublicWithdrawalCommand {{ Language = {Language} }}";
}

/// <summary>
/// The acknowledgement of the public form: the same for every notice, matched or not (it never tells whether the contract
/// reference and e-mail matched an account).
/// </summary>
/// <param name="Reference">The id of the stored notice (quote it in any later contact).</param>
/// <param name="ReceivedAt">The date and time of receipt (UTC): show it.</param>
public sealed record PublicWithdrawalAck(Guid Reference, DateTimeOffset ReceivedAt);

/// <summary>How the public form ended.</summary>
public enum PublicWithdrawalOutcome
{
    /// <summary>Stored (and processed when it matched): 202 with <see cref="PublicWithdrawalAck"/>.</summary>
    Received = 0,

    /// <summary>The Turnstile check failed: nothing stored (400 <c>turnstile-failed</c>).</summary>
    TurnstileFailed = 1,
}

/// <summary>The public form's result.</summary>
public sealed record PublicWithdrawalResult(PublicWithdrawalOutcome Outcome, PublicWithdrawalAck? Ack);

/// <summary>Maps withdrawal rows to the user-facing receipt.</summary>
internal static class WithdrawalMapping
{
    public static WithdrawalReceiptDto ToReceipt(WithdrawalRequest w, string currency, bool alreadyReceived) => new(
        w.Id,
        w.SubscriptionId,
        w.SubscriptionId is { } id ? BillingPlans.ContractRef(id) : w.ContractRef,
        w.Channel,
        w.Status,
        Utc.From(w.ReceivedAt),
        w.CompensationAmount,
        w.RefundAmount,
        currency,
        Utc.From(w.RefundDueBy),
        Utc.From(w.AckSentAt),
        alreadyReceived);
}

/// <summary>
/// Use case: step 1 of the online withdrawal function — what withdrawing the signed-in user's subscription now would refund.
/// Only the caller's own subscription (from the token). No running subscription: 409 <c>no-subscription</c>. No writes.
/// </summary>
public sealed class GetWithdrawalPreviewHandler(IBillingStore store, WithdrawalProcessor processor, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<WithdrawalPreviewDto> HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken)
            ?? (await store.ListSubscriptionsAsync(userId, cancellationToken)).FirstOrDefault()
            ?? throw new StateConflictException(BillingProblemCodes.NoSubscription, "There is no subscription.");
        var already = await processor.FindActiveAsync(subscription.Id, cancellationToken) is not null;
        var e = await processor.EstimateAsync(subscription, now, cancellationToken);
        return new WithdrawalPreviewDto(
            subscription.Id,
            BillingPlans.ContractRef(subscription.Id),
            e.Eligible && !already,
            already ? null : e.IneligibleReason,
            already,
            e.NoPayment,
            e.PaidGross,
            e.Compensation,
            e.Refund,
            e.Currency,
            e.Compensation > 0m,
            Utc.From(e.Deadline),
            Utc.From(now));
    }
}

/// <summary>
/// Use case: step 2 of the online withdrawal function ("Confirm withdrawal", CRD art. 11a). The signed-in user's own
/// current subscription only. Runs the <see cref="WithdrawalProcessor"/> with the receipt time = now. Idempotent: a second
/// call returns the earlier receipt (<c>alreadyReceived</c>). Ineligible: 409 <c>withdrawal-period-over</c> /
/// <c>withdrawal-not-eligible</c>; none: 409 <c>no-subscription</c>.
/// </summary>
public sealed class WithdrawMySubscriptionHandler(IBillingStore store, WithdrawalProcessor processor, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<WithdrawalReceiptDto> HandleAsync(WithdrawMySubscriptionRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var subscription = await store.FindCurrentSubscriptionAsync(userId, cancellationToken);
        if (subscription is null)
        {
            // Already withdrawn: a finished notice returns the earlier receipt (idempotent); an unfinished one (Received: the
            // refund or the provider cancel failed, but the subscription is already Withdrawn) is resumed below with its
            // original receipt time. Otherwise there is nothing to withdraw.
            var latest = (await store.ListSubscriptionsAsync(userId, cancellationToken)).FirstOrDefault();
            var earlier = latest is null ? null : await processor.FindActiveAsync(latest.Id, cancellationToken);
            if (latest is null || earlier is null)
            {
                throw new StateConflictException(BillingProblemCodes.NoSubscription, "There is no running subscription.");
            }

            if (earlier.Status != WithdrawalStatus.Received)
            {
                var currency = (await store.FindInitialPaymentAsync(latest.Id, cancellationToken))?.Currency ?? "EUR";
                return WithdrawalMapping.ToReceipt(earlier, currency, alreadyReceived: true);
            }

            subscription = latest;
        }

        var result = await processor.ProcessAsync(
            subscription,
            new WithdrawalNotice(
                WithdrawalChannel.Account,
                timeProvider.GetUtcNow().UtcDateTime,
                userId,
                caller.IpAddress,
                Name: null,
                Email: null,
                ContractRef: BillingPlans.ContractRef(subscription.Id),
                language,
                caller.SessionId),
            cancellationToken);
        return WithdrawalMapping.ToReceipt(result.Withdrawal, result.Currency, result.Outcome == WithdrawalProcessOutcome.AlreadyReceived);
    }
}

/// <summary>
/// Use case: the public withdrawal form (anonymous; Turnstile; rate-limited). The contract reference (the subscription id)
/// and the e-mail must both match (the e-mail case-insensitively); then the notice is processed like the online function
/// (ineligible ones are stored <c>Rejected</c>). Anything else is stored <c>Unmatched</c> for the admin queue, and no
/// e-mail is sent to an address the form gave (it could be anyone's). The answer is the same either way.
/// </summary>
public sealed class SubmitPublicWithdrawalHandler(
    ITurnstileVerifier turnstile,
    IBillingStore store,
    IUserAccounts accounts,
    WithdrawalProcessor processor,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<PublicWithdrawalResult> HandleAsync(SubmitPublicWithdrawalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        if (!await turnstile.VerifyAsync(request.TurnstileToken, caller.IpAddress, cancellationToken))
        {
            return new PublicWithdrawalResult(PublicWithdrawalOutcome.TurnstileFailed, null);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var notice = new WithdrawalNotice(
            WithdrawalChannel.PublicForm,
            now,
            ActorId: null,
            caller.IpAddress,
            request.Name,
            request.Email,
            request.ContractRef,
            command.Language);

        var subscription = Guid.TryParse(request.ContractRef.Trim(), out var subscriptionId)
            ? await store.GetSubscriptionAsync(subscriptionId, cancellationToken)
            : null;
        var account = subscription is null ? null : await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        var matched = subscription is not null && account is not null
            && string.Equals(account.Email.Trim(), request.Email.Trim(), StringComparison.OrdinalIgnoreCase);

        var result = matched
            ? await processor.ProcessAsync(subscription!, notice, cancellationToken)
            : await processor.RecordUnmatchedAsync(notice, userId: null, cancellationToken);

        // The earlier receipt when the contract was already withdrawn; otherwise this notice's.
        return new PublicWithdrawalResult(
            PublicWithdrawalOutcome.Received,
            new PublicWithdrawalAck(result.Withdrawal.Id, Utc.From(result.Outcome == WithdrawalProcessOutcome.AlreadyReceived ? now : result.Withdrawal.ReceivedAt)));
    }
}
