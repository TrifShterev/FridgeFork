using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>A raw webhook delivery (<c>POST /api/v1/billing/webhooks/stripe</c>).</summary>
/// <param name="Body">The raw request body, exactly as received (the signature covers it).</param>
/// <param name="Signature">The <c>Stripe-Signature</c> header, or null.</param>
public sealed record PaymentWebhookRequest(string Body, string? Signature)
{
    public override string ToString() => "PaymentWebhookRequest { }";
}

/// <summary>What happened to a delivery.</summary>
public enum PaymentWebhookOutcome
{
    /// <summary>Acted on (or nothing to do for this event's state).</summary>
    Processed = 0,

    /// <summary>The event was processed before: nothing done.</summary>
    Duplicate = 1,

    /// <summary>A type FridgeFork does not act on: recorded and acknowledged.</summary>
    Ignored = 2,
}

/// <summary>Rules for <see cref="PaymentWebhookRequest"/>.</summary>
public sealed class PaymentWebhookRequestValidator : AbstractValidator<PaymentWebhookRequest>
{
    public PaymentWebhookRequestValidator()
    {
        RuleFor(r => r.Body).NotEmpty();
        RuleFor(r => r.Signature).NotEmpty().MaximumLength(2000);
    }
}

/// <summary>
/// Use case: one verified payment-provider event, processed <b>idempotently</b> by its event id
/// (<see cref="IBillingStore.ClaimWebhookEventAsync"/>), with every step safe to repeat. The event only names its object; the
/// current state is read back from the provider, so late or out-of-order deliveries are harmless.
/// <list type="bullet">
/// <item><c>checkout.session.completed</c>: the contract is concluded → a <see cref="Subscription"/> row, the consent is
/// linked and the durable confirmation e-mail is sent. A trialing subscription starts its free trial (access until the trial
/// end + grace, <c>TrialUsedAt</c> set). A prepaid checkout that is already paid also records the payment and starts
/// access (for a prepaid trial row paid through the pay link: the year runs from the trial end, or from now if later).</item>
/// <item><c>checkout.session.async_payment_succeeded</c> / <c>payment_intent.succeeded</c> (prepaid): the delayed payment
/// arrived → payment + access.</item>
/// <item><c>checkout.session.async_payment_failed</c>: no payment → the subscription ends unpaid, no access.</item>
/// <item><c>customer.subscription.created</c> / <c>.updated</c> with status trialing: the free trial (as above); a
/// cancellation during the trial keeps access until the trial end.</item>
/// <item><c>invoice.paid</c> with an amount above 0: a <see cref="SubscriptionPayment"/> (the first is <c>IsInitial</c>) and
/// the tier until the period end + grace. The 0 € trial invoice grants and revokes nothing.</item>
/// <item><c>customer.subscription.trial_will_end</c>: the trial-ending e-mail (date, amount incl. VAT, how to cancel),
/// unless the subscription is already cancelled.</item>
/// <item><c>invoice.payment_failed</c>: logged; the provider retries and e-mails the customer.</item>
/// <item><c>customer.subscription.updated</c> / <c>.deleted</c>: renewal state and tier; deleted (or ended) → Ended and the
/// paid role removed.</item>
/// <item><c>charge.refunded</c>, <c>refund.*</c>: refund rows follow the provider's status; refunds made in the provider
/// dashboard are recorded too.</item>
/// </list>
/// A Business subscription (metadata <c>fridgefork_org</c>) never touches a personal role: its state is copied onto the
/// organization by <see cref="OrganizationBillingSync"/>. A failure marks the event failed and rethrows, so the provider
/// retries.
/// </summary>
public sealed partial class HandlePaymentWebhookHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionAccess access,
    OrganizationBillingSync organizationSync,
    IUserAdministration users,
    IAuditLogWriter audit,
    BillingOptions options,
    PlansOptions plans,
    TimeProvider timeProvider,
    ILogger<HandlePaymentWebhookHandler> logger)
{
    public async Task<PaymentWebhookOutcome> HandleAsync(PaymentWebhookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var evt = gateway.ParseWebhook(request.Body, request.Signature);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var claim = await store.ClaimWebhookEventAsync(
            new PaymentWebhookEvent { ProviderEventId = evt.EventId, Type = Truncate(evt.Type, 100), ReceivedAt = now },
            cancellationToken);
        if (claim == WebhookEventClaim.AlreadyProcessed)
        {
            return PaymentWebhookOutcome.Duplicate;
        }

        try
        {
            await DispatchAsync(evt, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEventFailed(logger, ex, evt.Type, evt.EventId);
            await store.MarkWebhookEventFailedAsync(evt.EventId, Truncate(ex.GetType().Name + ": " + ex.Message, 2000), CancellationToken.None);
            throw;
        }

        await store.MarkWebhookEventProcessedAsync(evt.EventId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return evt.Kind == PaymentEventKind.Ignored ? PaymentWebhookOutcome.Ignored : PaymentWebhookOutcome.Processed;
    }

    private Task DispatchAsync(PaymentEvent evt, DateTime now, CancellationToken ct) => evt.Kind switch
    {
        PaymentEventKind.CheckoutCompleted or PaymentEventKind.CheckoutAsyncPaymentSucceeded or PaymentEventKind.CheckoutAsyncPaymentFailed
            => OnCheckoutAsync(evt, now, ct),
        PaymentEventKind.PaymentSucceeded => OnPaymentSucceededAsync(evt, now, ct),
        PaymentEventKind.InvoicePaid => OnInvoicePaidAsync(evt, now, ct),
        PaymentEventKind.InvoicePaymentFailed => OnInvoicePaymentFailedAsync(evt),
        PaymentEventKind.SubscriptionCreated or PaymentEventKind.SubscriptionUpdated or PaymentEventKind.SubscriptionDeleted
            => OnSubscriptionChangedAsync(evt, now, ct),
        PaymentEventKind.TrialWillEnd => OnTrialWillEndAsync(evt, ct),
        PaymentEventKind.ChargeRefunded or PaymentEventKind.RefundUpdated => OnRefundAsync(evt, now, ct),
        _ => Task.CompletedTask,
    };

    // ------------------------------------------------------------------ Checkout

    private async Task OnCheckoutAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        var checkout = await gateway.GetCheckoutAsync(Require(evt.ObjectId), ct)
            ?? throw new InvalidOperationException("The provider does not know the checkout session yet.");
        var snapshot = checkout is { Mode: RenewalMode.AutoRenew, ProviderSubscriptionId: { } providerSubscriptionId }
            ? await gateway.GetSubscriptionAsync(providerSubscriptionId, ct)
            : null;
        var subscription = await EnsureSubscriptionAsync(checkout, now, ct, snapshot);
        if (subscription is null)
        {
            return;
        }

        if (evt.Kind == PaymentEventKind.CheckoutAsyncPaymentFailed)
        {
            if (!await store.HasPaymentsAsync(subscription.Id, ct) && subscription.Status == SubscriptionStatus.PendingStart)
            {
                subscription.Status = SubscriptionStatus.Ended;
                subscription.CanceledAt ??= now;
                await store.UpdateSubscriptionAsync(subscription, ct);
            }

            return;
        }

        if (checkout.Mode == RenewalMode.Prepaid && checkout.Paid)
        {
            await RecordPrepaidPaymentAsync(subscription, checkout, now, ct);
        }
    }

    private async Task OnPaymentSucceededAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        // Subscription invoices' payment intents carry no consent metadata: those are handled by invoice.paid.
        if (evt.ConsentId is not { } consentId || evt.ObjectId is null
            || await store.FindPaymentByProviderInvoiceIdAsync(evt.ObjectId, ct) is not null)
        {
            return;
        }

        var consent = await store.GetConsentAsync(consentId, ct);
        if (consent?.CheckoutId is null)
        {
            return;
        }

        var checkout = await gateway.GetCheckoutAsync(consent.CheckoutId, ct);
        if (checkout is not { Mode: RenewalMode.Prepaid, Paid: true })
        {
            return;
        }

        var subscription = await EnsureSubscriptionAsync(checkout, now, ct);
        if (subscription is not null)
        {
            await RecordPrepaidPaymentAsync(subscription, checkout, now, ct);
        }
    }

    /// <summary>
    /// The subscription row of a completed checkout: the stored one, or a new one built from the server-side consent (never
    /// from client data); for a Business checkout, from the provider metadata naming the organization (the session was
    /// created by FridgeFork's signed link, and the metadata is read back from the provider). Null when the checkout is not
    /// complete or not ours. A trialing provider subscription starts the free trial before the confirmation is sent.
    /// </summary>
    private async Task<Subscription?> EnsureSubscriptionAsync(CheckoutSnapshot checkout, DateTime now, CancellationToken ct, SubscriptionSnapshot? snapshot = null)
    {
        var provider = gateway.Provider;
        var existing = await store.FindByProviderCheckoutIdAsync(provider, checkout.CheckoutId, ct)
            ?? (checkout.ProviderSubscriptionId is { } subId ? await store.FindByProviderSubscriptionIdAsync(provider, subId, ct) : null);
        if (existing is not null)
        {
            if ((existing.ProviderSubscriptionId is null && checkout.ProviderSubscriptionId is not null)
                || (existing.ProviderCustomerId is null && checkout.CustomerId is not null)
                || existing.ProviderCheckoutId is null)
            {
                existing.ProviderSubscriptionId ??= checkout.ProviderSubscriptionId;
                existing.ProviderCustomerId ??= checkout.CustomerId;
                existing.ProviderCheckoutId ??= checkout.CheckoutId;
                await store.UpdateSubscriptionAsync(existing, ct);
            }

            await AfterEnsureAsync(existing, checkout.CheckoutId, snapshot, now, ct);
            return existing;
        }

        if (!checkout.Completed)
        {
            return null;
        }

        if (checkout.Metadata is { OrganizationId: { } organizationId } orgMetadata)
        {
            var built = await AddOrganizationRowAsync(orgMetadata, organizationId, checkout.CheckoutId, checkout.CustomerId, checkout.ProviderSubscriptionId, checkout.CompletedAt ?? now, ct);
            await AfterEnsureAsync(built, checkout.CheckoutId, snapshot, now, ct);
            return built;
        }

        var consent = checkout.Metadata is { } metadata
            ? await store.GetConsentAsync(metadata.ConsentId, ct)
            : await store.FindConsentByCheckoutIdAsync(checkout.CheckoutId, ct);
        if (consent is null
            || (checkout.Metadata is { } m && m.UserId != consent.UserId)
            || (consent.CheckoutId is not null && !string.Equals(consent.CheckoutId, checkout.CheckoutId, StringComparison.Ordinal)))
        {
            LogNotOurs(logger, checkout.CheckoutId);
            return null;
        }

        // The pay link of a prepaid trial: the payment belongs to the trial row the consent was linked to when the link was used.
        if (string.Equals(consent.WordingVersion, ConsentWording.TrialPayLinkVersion, StringComparison.Ordinal)
            && consent.SubscriptionId is { } trialId
            && await store.GetSubscriptionAsync(trialId, ct) is { } trialRow
            && trialRow.UserId == consent.UserId
            && trialRow.RenewalMode == RenewalMode.Prepaid)
        {
            if (trialRow.ProviderCustomerId is null && checkout.CustomerId is not null)
            {
                trialRow.ProviderCustomerId = checkout.CustomerId;
                await store.UpdateSubscriptionAsync(trialRow, ct);
            }

            await access.SendConfirmationAsync(trialRow, consent, ct);
            return trialRow;
        }

        var concluded = checkout.CompletedAt ?? now;
        var deadline = WithdrawalWindow.Deadline(concluded, options.Withdrawal.PeriodDays, options.Withdrawal.ResolveTimeZone());
        var added = await store.AddSubscriptionIfNewAsync(
            new Subscription
            {
                UserId = consent.UserId,
                Provider = provider,
                ProviderCustomerId = checkout.CustomerId,
                ProviderSubscriptionId = checkout.ProviderSubscriptionId,
                ProviderCheckoutId = checkout.CheckoutId,
                RenewalMode = checkout.Mode,
                PaymentMethodType = checkout.MethodType
                    ?? (checkout.Mode == RenewalMode.Prepaid ? PaymentMethodType.BankTransfer : PaymentMethodType.Card),
                ServiceStartsAt = consent.Ticked ? null : deadline.AddTicks(1),
                Tier = consent.Tier,
                Period = consent.Period,
                Status = SubscriptionStatus.PendingStart,
                ContractConcludedAt = concluded,
                WithdrawalDeadline = deadline,
                Region = checkout.Metadata?.Region ?? PriceRegion.Europe,
            },
            ct);

        await AfterEnsureAsync(added.Row, checkout.CheckoutId, snapshot, now, ct);
        return added.Row;
    }

    /// <summary>Starts a trial (when the provider says so) and then links + confirms (personal) or syncs (organization).</summary>
    private async Task AfterEnsureAsync(Subscription subscription, string checkoutId, SubscriptionSnapshot? snapshot, DateTime now, CancellationToken ct)
    {
        if (BillingPlans.IsOrganization(subscription))
        {
            if (snapshot is not null)
            {
                await ApplyOrganizationSnapshotAsync(subscription, snapshot, ended: false, now, ct);
            }

            return;
        }

        if (snapshot is not null)
        {
            await ApplyTrialAsync(subscription, snapshot, now, ct);
        }

        await LinkAndConfirmAsync(subscription, checkoutId, ct);
    }

    /// <summary>A Business subscription row: owned by the company admin who bought it, tied to the organization.</summary>
    private async Task<Subscription> AddOrganizationRowAsync(
        CheckoutMetadata metadata,
        Guid organizationId,
        string? checkoutId,
        string? customerId,
        string? providerSubscriptionId,
        DateTime concludedAt,
        CancellationToken ct)
    {
        var added = await store.AddSubscriptionIfNewAsync(
            new Subscription
            {
                UserId = metadata.UserId,
                OrganizationId = organizationId,
                Provider = gateway.Provider,
                ProviderCustomerId = customerId,
                ProviderSubscriptionId = providerSubscriptionId,
                ProviderCheckoutId = checkoutId,
                RenewalMode = RenewalMode.AutoRenew,
                PaymentMethodType = PaymentMethodType.Card,
                Tier = BillingTier.Business,
                Period = metadata.Period,
                Status = SubscriptionStatus.PendingStart,
                ContractConcludedAt = concludedAt,
                WithdrawalDeadline = null, // B2B: no consumer withdrawal right
                Region = metadata.Region,
                Quantity = 1,
            },
            ct);
        return added.Row;
    }

    private async Task LinkAndConfirmAsync(Subscription subscription, string checkoutId, CancellationToken ct)
    {
        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, ct)
            ?? await store.FindConsentByCheckoutIdAsync(checkoutId, ct);
        if (consent is null)
        {
            return;
        }

        if (consent.SubscriptionId is null)
        {
            await store.LinkConsentAsync(consent.Id, subscription.Id, ct);
            consent.SubscriptionId = subscription.Id;
        }

        await access.SendConfirmationAsync(subscription, consent, ct);
    }

    /// <summary>
    /// A personal subscription the provider reports as trialing: <see cref="SubscriptionStatus.Trialing"/> (or
    /// <see cref="SubscriptionStatus.CancelAtPeriodEnd"/> when cancelled during the trial), <c>TrialEndsAt</c>, and the
    /// period = the trial. Access is granted (trial end + grace) and <c>TrialUsedAt</c> set when the trial is new or moved.
    /// A subscription that has payments, or is over, is left alone.
    /// </summary>
    private async Task ApplyTrialAsync(Subscription subscription, SubscriptionSnapshot snapshot, DateTime now, CancellationToken ct)
    {
        if (snapshot.Status != ProviderSubscriptionStatus.Trialing || snapshot.TrialEnd is not { } trialEnd
            || BillingPlans.IsOrganization(subscription)
            || subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn
            || await store.HasPaymentsAsync(subscription.Id, ct))
        {
            return;
        }

        var target = snapshot.CancelAtPeriodEnd ? SubscriptionStatus.CancelAtPeriodEnd : SubscriptionStatus.Trialing;
        var trialMoved = subscription.TrialEndsAt != trialEnd;
        if (!trialMoved && subscription.Status == target)
        {
            return;
        }

        subscription.Status = target;
        subscription.TrialEndsAt = trialEnd;
        subscription.ServiceStartedAt ??= snapshot.CurrentPeriodStart is { } s && s <= now ? s : now;
        subscription.CurrentPeriodStart ??= snapshot.CurrentPeriodStart ?? now;
        subscription.CurrentPeriodEnd = trialEnd;
        subscription.CanceledAt = target == SubscriptionStatus.CancelAtPeriodEnd ? subscription.CanceledAt ?? snapshot.CanceledAt ?? now : null;
        if (snapshot is { Tier: { } tier, Period: { } period } && tier != BillingTier.Business)
        {
            subscription.Tier = tier;
            subscription.Period = period;
        }

        await store.UpdateSubscriptionAsync(subscription, ct);
        if (!trialMoved)
        {
            return;
        }

        _ = await users.MarkTrialUsedAsync(subscription.UserId, now, ct);
        await access.GrantAsync(subscription, options.AutoRenewAccessUntil(trialEnd), "trial", ct);
        await audit.WriteAsync(
            new AuditEntry(
                null,
                AuditActions.BillingTrialStarted,
                "Subscription",
                subscription.Id.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["renewalMode"] = "autoRenew",
                    ["trialEndsAt"] = Utc.From(trialEnd),
                })),
            ct);
    }

    /// <summary>A Business subscription's provider state → the row (status, trial, period, tier, kitchens) → the organization.</summary>
    private async Task ApplyOrganizationSnapshotAsync(Subscription subscription, SubscriptionSnapshot snapshot, bool ended, DateTime now, CancellationToken ct)
    {
        if (subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn)
        {
            return;
        }

        subscription.Quantity = Math.Max(1, snapshot.Quantity);
        if (snapshot.Period is { } period)
        {
            subscription.Period = period;
        }

        subscription.ProviderCustomerId ??= snapshot.CustomerId;
        if (ended || snapshot.Status == ProviderSubscriptionStatus.Ended)
        {
            subscription.Status = SubscriptionStatus.Ended;
            subscription.CanceledAt ??= snapshot.CanceledAt ?? snapshot.EndedAt ?? now;
        }
        else if (snapshot.Status == ProviderSubscriptionStatus.Incomplete)
        {
            // No payment and no trial yet: the organization is left alone.
        }
        else
        {
            if (snapshot.Status == ProviderSubscriptionStatus.Trialing && snapshot.TrialEnd is { } trialEnd)
            {
                subscription.TrialEndsAt = trialEnd;
            }

            subscription.Status = snapshot.CancelAtPeriodEnd ? SubscriptionStatus.CancelAtPeriodEnd
                : snapshot.Status == ProviderSubscriptionStatus.Trialing ? SubscriptionStatus.Trialing
                : SubscriptionStatus.Active;
            subscription.CanceledAt = snapshot.CancelAtPeriodEnd ? subscription.CanceledAt ?? snapshot.CanceledAt ?? now : null;
            subscription.ServiceStartedAt ??= now;
            subscription.CurrentPeriodStart = snapshot.CurrentPeriodStart ?? subscription.CurrentPeriodStart;
            subscription.CurrentPeriodEnd = snapshot.Status == ProviderSubscriptionStatus.Trialing && snapshot.TrialEnd is { } te
                ? te
                : snapshot.CurrentPeriodEnd ?? subscription.CurrentPeriodEnd;
        }

        await store.UpdateSubscriptionAsync(subscription, ct);
        await organizationSync.SyncAsync(subscription, ct);
    }

    private async Task RecordPrepaidPaymentAsync(Subscription subscription, CheckoutSnapshot checkout, DateTime now, CancellationToken ct)
    {
        var paymentRef = checkout.PaymentRef ?? throw new InvalidOperationException("A paid prepaid checkout has no payment reference yet.");
        var trialRow = subscription.TrialEndsAt is not null && !await store.HasPaymentsAsync(subscription.Id, ct);
        var start = subscription.ServiceStartsAt is { } startsAt && startsAt > now ? startsAt : now;

        if (trialRow)
        {
            // A prepaid trial paid through the pay link: the year runs from the trial end (or from now if that is later).
            start = subscription.TrialEndsAt is { } trialEnd && trialEnd > now ? trialEnd : now;
        }
        else
        {
            // A new prepaid year bought while another prepaid year of the account still runs (the renewal link) starts when
            // that one ends, so no paid day is lost; the billing job grants it then.
            var predecessorEnd = (await store.ListSubscriptionsAsync(subscription.UserId, ct))
                .Where(s => s.Id != subscription.Id && s.RenewalMode == RenewalMode.Prepaid && s.Status == SubscriptionStatus.Active
                    && s.CurrentPeriodEnd is { } e && e > now)
                .Select(s => s.CurrentPeriodEnd)
                .Max();
            if (predecessorEnd is { } previousEnd && previousEnd > start)
            {
                start = previousEnd;
                subscription.ServiceStartsAt = previousEnd;
            }
        }

        var end = start.AddYears(1);
        var added = await store.AddPaymentIfNewAsync(
            new SubscriptionPayment
            {
                SubscriptionId = subscription.Id,
                ProviderInvoiceId = paymentRef,
                ProviderPaymentRef = paymentRef,
                PeriodStart = start,
                PeriodEnd = end,
                PaidAt = now,
                AmountNet = checkout.AmountNet ?? 0m,
                Vat = checkout.Vat ?? 0m,
                AmountGross = checkout.AmountGross ?? 0m,
                Currency = checkout.Currency,
                IsInitial = true,
            },
            ct);
        var lapsedTrial = trialRow && subscription.Status == SubscriptionStatus.Ended;
        if (!added.Added || subscription.Status == SubscriptionStatus.Withdrawn || (subscription.Status == SubscriptionStatus.Ended && !lapsedTrial))
        {
            return;
        }

        subscription.CurrentPeriodStart = start;
        subscription.CurrentPeriodEnd = end;
        subscription.PaymentMethodType = checkout.MethodType ?? subscription.PaymentMethodType;
        if (trialRow)
        {
            // Access continues without a gap: granted until the paid year's end right away.
            subscription.Status = SubscriptionStatus.Active;
            subscription.CanceledAt = null;
            subscription.ServiceStartedAt ??= now;
            await store.UpdateSubscriptionAsync(subscription, ct);
            await access.GrantAsync(subscription, end, "prepaid-trial-paid", ct);
        }
        else if (start <= now)
        {
            subscription.Status = SubscriptionStatus.Active;
            subscription.ServiceStartedAt ??= start;
            await store.UpdateSubscriptionAsync(subscription, ct);
            await access.GrantAsync(subscription, end, "prepaid", ct);
        }
        else
        {
            // Deferred start: paid now, access from ServiceStartsAt (the W2c start worker grants it).
            await store.UpdateSubscriptionAsync(subscription, ct);
        }
    }

    // ------------------------------------------------------------------ Invoices

    private async Task OnInvoicePaidAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        var invoice = await gateway.GetInvoiceAsync(Require(evt.ObjectId), ct)
            ?? throw new InvalidOperationException("The provider does not know the invoice yet.");
        if (invoice.ProviderSubscriptionId is null || !invoice.Paid || invoice.AmountGross <= 0m)
        {
            return; // not a subscription invoice, or the 0 € invoice that opens a free trial: nothing granted or revoked
        }

        var subscription = await FindOrBuildSubscriptionAsync(invoice.ProviderSubscriptionId, now, ct);
        if (subscription is null)
        {
            return;
        }

        var isInitial = !await store.HasPaymentsAsync(subscription.Id, ct);
        var added = await store.AddPaymentIfNewAsync(
            new SubscriptionPayment
            {
                SubscriptionId = subscription.Id,
                ProviderInvoiceId = invoice.InvoiceId,
                ProviderPaymentRef = invoice.PaymentRef,
                PeriodStart = invoice.PeriodStart,
                PeriodEnd = invoice.PeriodEnd,
                PaidAt = invoice.PaidAt ?? now,
                AmountNet = invoice.AmountNet,
                Vat = invoice.Vat,
                AmountGross = invoice.AmountGross,
                Currency = invoice.Currency,
                IsInitial = isInitial,
            },
            ct);
        if (!added.Added)
        {
            return;
        }

        if (subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn)
        {
            LogPaidAfterEnd(logger, subscription.Id, invoice.InvoiceId);
            return;
        }

        subscription.CurrentPeriodStart = invoice.PeriodStart;
        subscription.CurrentPeriodEnd = invoice.PeriodEnd;
        subscription.ServiceStartedAt ??= invoice.PeriodStart <= now ? invoice.PeriodStart : now;
        subscription.PaymentMethodType = invoice.MethodType ?? subscription.PaymentMethodType;
        if (subscription.Status is SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing)
        {
            subscription.Status = SubscriptionStatus.Active;
        }

        await store.UpdateSubscriptionAsync(subscription, ct);
        if (BillingPlans.IsOrganization(subscription))
        {
            await organizationSync.SyncAsync(subscription, ct);
            return;
        }

        // Period end + Billing:AccessGraceDays: a late SEPA debit or a payment retry does not cut access; an ended
        // subscription still revokes at once (customer.subscription.deleted).
        await access.GrantAsync(subscription, options.AutoRenewAccessUntil(invoice.PeriodEnd), isInitial ? "initial" : "renewal", ct);
    }

    private Task OnInvoicePaymentFailedAsync(PaymentEvent evt)
    {
        LogInvoicePaymentFailed(logger, evt.ObjectId);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ Subscriptions

    private async Task OnSubscriptionChangedAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        var providerSubscriptionId = Require(evt.ObjectId);
        var snapshot = await gateway.GetSubscriptionAsync(providerSubscriptionId, ct);
        var subscription = await FindOrBuildSubscriptionAsync(providerSubscriptionId, now, ct, snapshot);
        if (subscription is null || subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn)
        {
            return;
        }

        var ended = evt.Kind == PaymentEventKind.SubscriptionDeleted || snapshot is null || snapshot.Status == ProviderSubscriptionStatus.Ended;
        if (BillingPlans.IsOrganization(subscription))
        {
            if (snapshot is not null)
            {
                await ApplyOrganizationSnapshotAsync(subscription, snapshot, ended, now, ct);
            }
            else
            {
                subscription.Status = SubscriptionStatus.Ended;
                subscription.CanceledAt ??= now;
                await store.UpdateSubscriptionAsync(subscription, ct);
                await organizationSync.SyncAsync(subscription, ct);
            }

            return;
        }

        if (snapshot is { Tier: { } tier, Period: { } period } && tier != BillingTier.Business)
        {
            subscription.Tier = tier;
            subscription.Period = period;
        }

        if (ended)
        {
            subscription.Status = SubscriptionStatus.Ended;
            subscription.CanceledAt ??= snapshot?.CanceledAt ?? snapshot?.EndedAt ?? now;
            await store.UpdateSubscriptionAsync(subscription, ct);
            await access.RevokeAsync(subscription, "subscription-ended", ct);
            return;
        }

        if (snapshot!.Status == ProviderSubscriptionStatus.Trialing && !await store.HasPaymentsAsync(subscription.Id, ct))
        {
            await ApplyTrialAsync(subscription, snapshot, now, ct);
            return;
        }

        if (snapshot.CancelAtPeriodEnd && subscription.Status is SubscriptionStatus.Active or SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing)
        {
            subscription.Status = SubscriptionStatus.CancelAtPeriodEnd;
            subscription.CanceledAt ??= snapshot.CanceledAt ?? now;
        }
        else if (!snapshot.CancelAtPeriodEnd && subscription.Status == SubscriptionStatus.CancelAtPeriodEnd)
        {
            subscription.Status = SubscriptionMapping.ResumedStatus(subscription, now);
            subscription.CanceledAt = null;
        }

        await store.UpdateSubscriptionAsync(subscription, ct);
    }

    /// <summary>
    /// <c>customer.subscription.trial_will_end</c>: e-mails the trial end, the amount that will be charged then (list price of
    /// the row's region × quantity, VAT included) and how to cancel. Nothing is sent when the trial was cancelled already or
    /// the subscription is unknown.
    /// </summary>
    private async Task OnTrialWillEndAsync(PaymentEvent evt, CancellationToken ct)
    {
        var providerSubscriptionId = Require(evt.ObjectId);
        var subscription = await store.FindByProviderSubscriptionIdAsync(gateway.Provider, providerSubscriptionId, ct);
        if (subscription is not { Status: SubscriptionStatus.Trialing })
        {
            return;
        }

        var snapshot = await gateway.GetSubscriptionAsync(providerSubscriptionId, ct);
        if (snapshot is null || snapshot.CancelAtPeriodEnd || snapshot.Status != ProviderSubscriptionStatus.Trialing)
        {
            return;
        }

        var trialEnd = snapshot.TrialEnd ?? subscription.TrialEndsAt ?? subscription.CurrentPeriodEnd;
        if (trialEnd is null)
        {
            return;
        }

        var amount = plans.PricesFor(subscription.Region).For(subscription.Tier, subscription.Period) * Math.Max(1, subscription.Quantity);
        await access.SendTrialEndingAsync(subscription, trialEnd.Value, amount, plans.Currency, ct);
    }

    /// <summary>
    /// The stored subscription of a provider subscription, or — when its checkout event has not arrived yet — one built from
    /// the provider subscription's metadata: for Business, straight from it (organization + company admin); else through the
    /// consent → checkout session.
    /// </summary>
    private async Task<Subscription?> FindOrBuildSubscriptionAsync(
        string providerSubscriptionId, DateTime now, CancellationToken ct, SubscriptionSnapshot? known = null)
    {
        var stored = await store.FindByProviderSubscriptionIdAsync(gateway.Provider, providerSubscriptionId, ct);
        if (stored is not null)
        {
            return stored;
        }

        var snapshot = known ?? await gateway.GetSubscriptionAsync(providerSubscriptionId, ct);
        if (snapshot?.Metadata is not { } metadata)
        {
            return null;
        }

        if (metadata.OrganizationId is { } organizationId)
        {
            var row = await AddOrganizationRowAsync(
                metadata, organizationId, checkoutId: null, snapshot.CustomerId, providerSubscriptionId, snapshot.CurrentPeriodStart ?? now, ct);
            await ApplyOrganizationSnapshotAsync(row, snapshot, ended: false, now, ct);
            return row;
        }

        var consent = await store.GetConsentAsync(metadata.ConsentId, ct);
        if (consent?.CheckoutId is null)
        {
            return null;
        }

        var checkout = await gateway.GetCheckoutAsync(consent.CheckoutId, ct);
        return checkout is null ? null : await EnsureSubscriptionAsync(checkout, now, ct, snapshot);
    }

    // ------------------------------------------------------------------ Refunds

    private async Task OnRefundAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        if (evt.PaymentRef is null)
        {
            return;
        }

        foreach (var refund in await gateway.ListRefundsAsync(evt.PaymentRef, ct))
        {
            await SyncRefundAsync(refund, now, ct);
        }
    }

    private async Task SyncRefundAsync(GatewayRefund refund, DateTime now, CancellationToken ct)
    {
        var completedAt = refund.Status is RefundStatus.Succeeded or RefundStatus.Failed ? now : (DateTime?)null;
        var stored = await store.FindRefundByProviderIdAsync(refund.ProviderRefundId, ct)
            ?? (refund.RefundId is { } localId ? await store.GetRefundAsync(localId, ct) : null);
        if (stored is not null)
        {
            if (stored.Status != refund.Status || stored.ProviderRefundId is null)
            {
                _ = await store.SetRefundStatusAsync(stored.Id, refund.Status, refund.ProviderRefundId, completedAt, ct);
            }

            return;
        }

        var payment = await store.FindPaymentByProviderRefAsync(refund.PaymentRef, ct);
        if (payment is null)
        {
            return;
        }

        _ = await store.AddExternalRefundAsync(
            new Refund
            {
                PaymentId = payment.Id,
                Kind = RefundKind.Goodwill,
                Amount = refund.Amount,
                Reason = "Refunded at the payment provider.",
                InitiatedBy = null,
                ProviderRefundId = refund.ProviderRefundId,
                Status = refund.Status,
                CreatedAt = now,
                CompletedAt = completedAt,
            },
            ct);
    }

    private static string Require(string? objectId) =>
        objectId ?? throw new InvalidOperationException("The event names no object.");

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    [LoggerMessage(Level = LogLevel.Error, Message = "Payment webhook {EventType} {EventId} failed; the provider will retry")]
    private static partial void LogEventFailed(ILogger logger, Exception exception, string eventType, string eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checkout {CheckoutId} has no matching consent; ignored")]
    private static partial void LogNotOurs(ILogger logger, string checkoutId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invoice {InvoiceId} was paid after subscription {SubscriptionId} ended; no access granted (refund in admin)")]
    private static partial void LogPaidAfterEnd(ILogger logger, Guid subscriptionId, string invoiceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Invoice {InvoiceId} payment failed; the provider retries")]
    private static partial void LogInvoicePaymentFailed(ILogger logger, string? invoiceId);
}
