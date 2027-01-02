using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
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
/// <para>
/// <b>Repeatable.</b> The steps of an event are separate commits, so it can stop between any two of them. Every step therefore
/// compares the wanted state with the stored one and writes only the difference, and no step is skipped because an earlier one
/// is already there. Only a save that later deliveries read as "this is done" (the subscription ended, the trial used, the
/// failed invoice noted) comes last. Running an event again finishes what is missing; running a finished one writes nothing.
/// </para>
/// <para>
/// <b>One at a time per customer.</b> The provider sends the events of one purchase within a second, often in parallel. They
/// run one after another under an application lock on the provider customer. The event is claimed before the lock (a delivery
/// that is done already is answered without waiting) and <b>again inside it</b>, because a second delivery of the same event
/// may have finished it meanwhile. The claim is not exclusive: an event without <c>ProcessedAt</c> can always be taken again.
/// So a delivery that does not get the lock in time, fails, or dies with its process leaves the event open; the first two
/// answer 5xx, and the provider delivers it again. The lock itself belongs to a database session and is gone when the process is.
/// </para>
/// <list type="bullet">
/// <item><c>checkout.session.completed</c>: the contract is concluded → a <see cref="Subscription"/> row, the consent is
/// linked and the durable confirmation e-mail is sent. A trialing subscription starts its free trial (access until the trial
/// end + grace while it renews, <c>TrialUsedAt</c> set). A prepaid checkout that is already paid also records the payment and starts
/// access (for a prepaid trial row paid through the pay link: the year runs from the trial end, or from now if later). When
/// that year is paid already (the link was used twice), or the contract was over before the money came (withdrawn), the
/// payment is recorded and reported to the admins (<c>billing.duplicate-payment</c>), and changes nothing else.</item>
/// <item><c>checkout.session.async_payment_succeeded</c> / <c>payment_intent.succeeded</c> (prepaid): the delayed payment
/// arrived → payment + access.</item>
/// <item><c>checkout.session.async_payment_failed</c>: no payment → the subscription ends unpaid, no access.</item>
/// <item><c>customer.subscription.created</c> / <c>.updated</c> with status trialing: the free trial (as above); a
/// cancellation during the trial keeps access until exactly the trial end (no grace; resuming restores it).</item>
/// <item><c>invoice.paid</c> with an amount above 0: a <see cref="SubscriptionPayment"/> (the first is <c>IsInitial</c>) and
/// the tier until the period end + grace (exactly the period end when renewal is off). The 0 € trial invoice grants and
/// revokes nothing.</item>
/// <item><c>customer.subscription.updated</c> that stops or restarts the renewal: the plan end moves to the exact period
/// end, or back to period end + grace (<see cref="BillingOptions.AccessUntil"/>).</item>
/// <item><c>customer.subscription.trial_will_end</c>: the trial-ending e-mail (date, amount — Business excl. VAT — and how to cancel),
/// unless the subscription is already cancelled.</item>
/// <item><c>invoice.payment_failed</c> (a renewal, the first charge after a trial, or a Business kitchen proration): the
/// subscription (personal or Business) records <c>PaymentFailedAt</c> (the first failure) and <c>PaymentFailedInvoiceId</c>;
/// once per failed invoice (the provider's retries of the same invoice send the event again) the failed-payment e-mail with
/// the provider's hosted pay link goes out and <c>billing.payment-failed</c> is audited. Access is not cut: the provider
/// retries, and when it gives up <c>customer.subscription.deleted</c> ends the subscription. The end and a withdrawal clear
/// both fields; <c>invoice.paid</c> clears them only for the failed invoice or an invoice that covers the unpaid period —
/// a Business kitchen proration paid while a renewal is unpaid is recorded, nothing more (no clearing, no new period, no
/// longer expiry). While a renewal is unpaid (a failure is open, or the provider reports past due, in
/// either event order) a Business row keeps its paid-through period, so <c>BusinessExpiresAt</c> is never extended; the
/// personal plan end only moves on <c>invoice.paid</c> anyway.</item>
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
    BusinessHolderSync holders,
    IOrganizationStore organizations,
    IUserAdministration users,
    IUserAccounts accounts,
    BillingAudit audit,
    BillingOptions options,
    PlansOptions plans,
    TimeProvider timeProvider,
    ILogger<HandlePaymentWebhookHandler> logger)
{
    /// <summary>How long a delivery waits for the earlier ones of the same customer before it answers 5xx and comes again later.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The lock that keeps the events of one provider customer apart (<see cref="IBillingStore.RunExclusiveAsync"/>).</summary>
    internal static string CustomerLock(PaymentProvider provider, string customerId) => $"customer:{provider}:{customerId}";

    /// <summary>
    /// The lock of a subscription row that has no provider customer yet, and so no <see cref="CustomerLock"/>. The customer is
    /// stored under it. Lock order: <see cref="SubscriptionWrites"/>.
    /// </summary>
    internal static string RowLock(Guid subscriptionId) => $"subscription:{subscriptionId:N}";

    public async Task<PaymentWebhookOutcome> HandleAsync(PaymentWebhookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var evt = gateway.ParseWebhook(request.Body, request.Signature);
        if (await ClaimAsync(evt, cancellationToken) == WebhookEventClaim.AlreadyProcessed)
        {
            return PaymentWebhookOutcome.Duplicate;
        }

        try
        {
            if (evt.Kind == PaymentEventKind.Ignored || await CustomerOfAsync(evt, cancellationToken) is not { } customerId)
            {
                return await ProcessAsync(evt, cancellationToken);
            }

            return await store.RunExclusiveAsync(
                CustomerLock(gateway.Provider, customerId),
                LockTimeout,
                async ct => await ClaimAsync(evt, ct) == WebhookEventClaim.AlreadyProcessed
                    ? PaymentWebhookOutcome.Duplicate
                    : await ProcessAsync(evt, ct),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // ProcessedAt stays empty, so the next delivery runs the event again from the start.
            LogEventFailed(logger, ex, evt.Type, evt.EventId);
            await store.MarkWebhookEventFailedAsync(evt.EventId, Truncate(ex.GetType().Name + ": " + ex.Message, 2000), CancellationToken.None);
            throw;
        }
    }

    private Task<WebhookEventClaim> ClaimAsync(PaymentEvent evt, CancellationToken ct) =>
        store.ClaimWebhookEventAsync(
            new PaymentWebhookEvent { ProviderEventId = evt.EventId, Type = Truncate(evt.Type, 100), ReceivedAt = timeProvider.GetUtcNow().UtcDateTime },
            ct);

    private async Task<PaymentWebhookOutcome> ProcessAsync(PaymentEvent evt, CancellationToken ct)
    {
        await DispatchAsync(evt, timeProvider.GetUtcNow().UtcDateTime, ct);

        // All work is done: note it even when the provider has hung up by now.
        await store.MarkWebhookEventProcessedAsync(evt.EventId, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
        return evt.Kind == PaymentEventKind.Ignored ? PaymentWebhookOutcome.Ignored : PaymentWebhookOutcome.Processed;
    }

    /// <summary>
    /// The provider customer whose events wait for each other: the one in the event, else (a refund object names none) the one
    /// of the subscription the payment belongs to. Null when neither is known: then the event runs without a lock.
    /// </summary>
    private async Task<string?> CustomerOfAsync(PaymentEvent evt, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(evt.CustomerId))
        {
            return evt.CustomerId;
        }

        return evt.PaymentRef is { } paymentRef && await store.FindPaymentByProviderRefAsync(paymentRef, ct) is { } payment
            ? (await store.GetSubscriptionAsync(payment.SubscriptionId, ct))?.ProviderCustomerId
            : null;
    }

    private Task DispatchAsync(PaymentEvent evt, DateTime now, CancellationToken ct) => evt.Kind switch
    {
        PaymentEventKind.CheckoutCompleted or PaymentEventKind.CheckoutAsyncPaymentSucceeded or PaymentEventKind.CheckoutAsyncPaymentFailed
            => OnCheckoutAsync(evt, now, ct),
        PaymentEventKind.PaymentSucceeded => OnPaymentSucceededAsync(evt, now, ct),
        PaymentEventKind.InvoicePaid => OnInvoicePaidAsync(evt, now, ct),
        PaymentEventKind.InvoicePaymentFailed => OnInvoicePaymentFailedAsync(evt, now, ct),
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
                _ = BillingPlans.ClearPaymentFailure(subscription);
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
        // Subscription invoices' payment intents carry no consent metadata: those are handled by invoice.paid. A payment that is
        // recorded already is no reason to stop: the delivery that recorded it may have failed before it gave the access.
        if (evt.ConsentId is not { } consentId || evt.ObjectId is null)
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

        // The pay link of a prepaid trial: the payment belongs to the trial's own row, not to a new contract.
        if (string.Equals(consent.WordingVersion, ConsentWording.TrialPayLinkVersion, StringComparison.Ordinal)
            && await TrialOfAsync(consent, ct) is { } trialRow)
        {
            if (trialRow.ProviderCustomerId is null && checkout.CustomerId is { } customerId)
            {
                // An action that found the row without a customer runs under the row lock: wait for it, and go on with the row as
                // it left it. A later one sees the customer and waits for this delivery.
                var trialId = trialRow.Id;
                trialRow = await store.RunExclusiveAsync(
                    RowLock(trialId),
                    LockTimeout,
                    async inner =>
                    {
                        await store.SetProviderCustomerAsync(trialId, customerId, inner);
                        return await store.GetSubscriptionAsync(trialId, inner) ?? throw new EntityNotFoundException("Subscription", trialId.ToString());
                    },
                    ct);
            }

            if (IsOver(trialRow))
            {
                // Withdrawn meanwhile: the payment buys nothing (RecordPrepaidPaymentAsync reports it). The consent is not
                // linked, because a linked one is a contract the customer gets a confirmation for.
                return trialRow;
            }

            if (consent.SubscriptionId is null)
            {
                await store.LinkConsentAsync(consent.Id, trialRow.Id, ct);
                consent.SubscriptionId = trialRow.Id;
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

    /// <summary>
    /// The prepaid trial that a pay-link consent pays for: the linked one (an earlier delivery linked it; consents stored before
    /// 2027 were linked when the link was opened), else the account's prepaid trial. An account gets one free trial, so there is
    /// at most one.
    /// </summary>
    private async Task<Subscription?> TrialOfAsync(ImmediateStartConsent consent, CancellationToken ct) =>
        (await store.ListSubscriptionsAsync(consent.UserId, ct)).FirstOrDefault(s =>
            s is { RenewalMode: RenewalMode.Prepaid, OrganizationId: null, TrialEndsAt: not null }
            && (consent.SubscriptionId is null || s.Id == consent.SubscriptionId));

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

    /// <summary>
    /// A Business subscription row, tied to the organization. Its holder is the Owner who bought it; when they are not a live Owner
    /// any more (the Owner changed during the purchase), a live one. With nobody left the buyer stays the holder, and
    /// <see cref="BusinessHolderSync"/> logs a warning.
    /// </summary>
    private async Task<Subscription> AddOrganizationRowAsync(
        CheckoutMetadata metadata,
        Guid organizationId,
        string? checkoutId,
        string? customerId,
        string? providerSubscriptionId,
        DateTime concludedAt,
        CancellationToken ct)
    {
        var detail = await organizations.GetAsync(organizationId, ct);
        var holder = detail is null
            ? null
            : await holders.ChooseAsync(detail, await store.ListOrganizationSubscriptionsAsync(organizationId, ct), wanted: metadata.UserId, ct);
        if (holder is { } successor && successor != metadata.UserId && customerId is not null)
        {
            // The change of the Owner found no subscription yet, so the provider still writes to the buyer. Before the row is
            // added: a later delivery finds the row and does not come here again.
            await holders.TellProviderAsync(detail!, customerId, successor, ct);
        }

        var added = await store.AddSubscriptionIfNewAsync(
            new Subscription
            {
                UserId = holder ?? metadata.UserId,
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

        if (!IsOver(subscription))
        {
            await access.SendConfirmationAsync(subscription, consent, ct);
        }
    }

    /// <summary>
    /// The contract is over: a payment gives no access any more, and its confirmation is not sent any more. A prepaid trial that
    /// lapsed unpaid is not over in this sense: the payment that comes late still turns it into the paid year.
    /// </summary>
    private static bool IsOver(Subscription subscription) =>
        subscription.Status == SubscriptionStatus.Withdrawn
        || (subscription.Status == SubscriptionStatus.Ended
            && !(subscription.RenewalMode == RenewalMode.Prepaid && ShowsTrial(subscription)));

    /// <summary>
    /// The row still shows its free trial (no paid year after it). Read from the period and not from the payments, because the
    /// payment row comes first and the save after it may have failed.
    /// </summary>
    private static bool ShowsTrial(Subscription subscription) =>
        subscription.TrialEndsAt is { } trialEndsAt
        && (subscription.CurrentPeriodEnd is null || subscription.CurrentPeriodEnd <= trialEndsAt);

    /// <summary>
    /// A personal subscription the provider reports as trialing: <see cref="SubscriptionStatus.Trialing"/> (or
    /// <see cref="SubscriptionStatus.CancelAtPeriodEnd"/> when cancelled during the trial), <c>TrialEndsAt</c>, and the
    /// period = the trial. Access is granted (trial end + grace; exactly the trial end when cancelled) when the trial is new or
    /// moved, or when an earlier delivery stopped before it had granted it; else a cancel or resume only moves the access end.
    /// Then the trial is audited (once per trial end) and, last, <c>TrialUsedAt</c> is set: while it is empty the start is not
    /// finished. A subscription that has payments, or is over, is left alone.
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

        var stored = RowState.Of(subscription);
        var target = snapshot.CancelAtPeriodEnd ? SubscriptionStatus.CancelAtPeriodEnd : SubscriptionStatus.Trialing;
        var trialMoved = subscription.TrialEndsAt != trialEnd;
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

        await SaveAsync(subscription, stored, ct);

        // The saved row does not say whether the access followed. An account without any plan, or one whose trial is not marked
        // as used, is the sign of a delivery that stopped in between: nobody can take the plan away while the trial runs.
        var account = await accounts.FindByIdAsync(subscription.UserId, ct);
        var until = options.AccessUntil(subscription, trialEnd);
        if (trialMoved || account is { TrialUsedAt: null } || (account is not null && !Roles.AtLeast(account.Roles, RoleLevel.Pro)))
        {
            await access.GrantAsync(subscription, until, "trial", ct);
        }
        else
        {
            // Cancelled during the trial: access ends exactly at the trial end; turned back on: the grace returns.
            await access.AdjustAccessEndAsync(subscription, until, RenewalReason(subscription), ct);
        }

        await audit.WriteOnceAsync(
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
        if (account is { TrialUsedAt: null })
        {
            _ = await users.MarkTrialUsedAsync(subscription.UserId, now, ct);
        }
    }

    /// <summary>Why the access end follows the subscription's renewal state (for the audit row).</summary>
    private static string RenewalReason(Subscription subscription) =>
        subscription.Status == SubscriptionStatus.CancelAtPeriodEnd ? "canceled" : "resumed";

    /// <summary>
    /// Ends a subscription. What it gave is taken away <b>first</b> (personal: the paid role; Business: the organization's
    /// access), the row becomes Ended last: an ended row is where every later delivery stops, so it must not exist before the
    /// access is gone.
    /// </summary>
    private async Task EndAsync(Subscription subscription, DateTime endedAt, CancellationToken ct)
    {
        subscription.Status = SubscriptionStatus.Ended;
        subscription.CanceledAt ??= endedAt;
        _ = BillingPlans.ClearPaymentFailure(subscription);
        if (BillingPlans.IsOrganization(subscription))
        {
            await organizationSync.SyncAsync(subscription, ct);
        }
        else
        {
            await access.RevokeAsync(subscription, "subscription-ended", ct);
        }

        await store.UpdateSubscriptionAsync(subscription, ct);
    }

    /// <summary>Writes the row only when a column changed, so a repeated delivery leaves it untouched.</summary>
    private async Task SaveAsync(Subscription subscription, RowState stored, CancellationToken ct)
    {
        if (RowState.Of(subscription) != stored)
        {
            await store.UpdateSubscriptionAsync(subscription, ct);
        }
    }

    /// <summary>The columns of a subscription row that a webhook can change.</summary>
    private sealed record RowState(
        SubscriptionStatus Status,
        BillingTier Tier,
        BillingPeriod Period,
        int Quantity,
        PaymentMethodType PaymentMethodType,
        string? ProviderCustomerId,
        DateTime? ServiceStartsAt,
        DateTime? ServiceStartedAt,
        DateTime? CurrentPeriodStart,
        DateTime? CurrentPeriodEnd,
        DateTime? TrialEndsAt,
        DateTime? CanceledAt,
        DateTime? PaymentFailedAt,
        string? PaymentFailedInvoiceId)
    {
        public static RowState Of(Subscription s) => new(
            s.Status, s.Tier, s.Period, s.Quantity, s.PaymentMethodType, s.ProviderCustomerId, s.ServiceStartsAt, s.ServiceStartedAt,
            s.CurrentPeriodStart, s.CurrentPeriodEnd, s.TrialEndsAt, s.CanceledAt, s.PaymentFailedAt, s.PaymentFailedInvoiceId);
    }

    /// <summary>A Business subscription's provider state → the row (status, trial, period, tier, kitchens) → the organization.</summary>
    private async Task ApplyOrganizationSnapshotAsync(Subscription subscription, SubscriptionSnapshot snapshot, bool ended, DateTime now, CancellationToken ct)
    {
        if (subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn)
        {
            return;
        }

        var stored = RowState.Of(subscription);
        subscription.Quantity = Math.Max(1, snapshot.Quantity);
        if (snapshot.Period is { } period)
        {
            subscription.Period = period;
        }

        subscription.ProviderCustomerId ??= snapshot.CustomerId;
        if (ended || snapshot.Status == ProviderSubscriptionStatus.Ended)
        {
            await EndAsync(subscription, snapshot.CanceledAt ?? snapshot.EndedAt ?? now, ct);
            return;
        }

        // Incomplete: no payment and no trial yet, so the organization is left alone.
        if (snapshot.Status != ProviderSubscriptionStatus.Incomplete)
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

            // While the renewal is unpaid (PaymentFailedAt set, or the provider says past due — whichever event comes first)
            // the period stays at the paid-through point, so BusinessExpiresAt never moves on for an unpaid period.
            await BusinessReads.ApplyProviderPeriodAsync(store, subscription, snapshot, ct);
        }

        await SaveAsync(subscription, stored, ct);
        await organizationSync.SyncAsync(subscription, ct);
    }

    /// <summary>
    /// A paid prepaid year: the payment row, the year on the subscription, the access. A delivery that finds the payment
    /// recorded already takes the year from it and goes on with the next step, so an earlier one that stopped is finished.
    /// A payment that was given back in full meanwhile changes nothing any more.
    /// <para>
    /// <b>Paid twice.</b> A prepaid contract is one year, paid once; the next year is a new contract with its own row. So a
    /// further payment for a row that is paid (the pay link of a trial, used twice) buys nothing: it is recorded for the same
    /// year as the first one, not as the initial payment, and the admins are told (<see cref="ReportUselessPaymentAsync"/>). The
    /// year, the status and the access stay as they are, whenever it arrives. A payment that was given back in full does not
    /// count as the first one.
    /// </para>
    /// <para>
    /// <b>Paid after the end.</b> A bank transfer, or a pay page that was still open, can bring the money after the contract was
    /// withdrawn. It is recorded, gives no access, and the admins are told in the same way.
    /// </para>
    /// </summary>
    private async Task RecordPrepaidPaymentAsync(Subscription subscription, CheckoutSnapshot checkout, DateTime now, CancellationToken ct)
    {
        var paymentRef = checkout.PaymentRef ?? throw new InvalidOperationException("A paid prepaid checkout has no payment reference yet.");
        var stored = RowState.Of(subscription);
        var payments = await store.ListPaymentsAsync(subscription.Id, ct);

        // The row still shows its free trial: this payment (through the pay link) turns it into the paid year.
        var onTrial = ShowsTrial(subscription);
        var payment = payments.FirstOrDefault(p => string.Equals(p.ProviderInvoiceId, paymentRef, StringComparison.Ordinal));
        var isNew = payment is null;
        if (payment is null)
        {
            var paidBy = payments.Where(p => !PrepaidYears.IsRefunded(p)).OrderByDescending(p => p.IsInitial).ThenBy(p => p.PaidAt).FirstOrDefault();
            var from = paidBy?.PeriodStart ?? await PrepaidStartAsync(subscription, now, ct);
            payment = (await store.AddPaymentIfNewAsync(
                new SubscriptionPayment
                {
                    SubscriptionId = subscription.Id,
                    ProviderInvoiceId = paymentRef,
                    ProviderPaymentRef = paymentRef,
                    PeriodStart = from,
                    PeriodEnd = paidBy?.PeriodEnd ?? from.AddYears(1),
                    PaidAt = now,
                    AmountNet = checkout.AmountNet ?? 0m,
                    Vat = checkout.Vat ?? 0m,
                    AmountGross = checkout.AmountGross ?? 0m,
                    Currency = checkout.Currency,
                    IsInitial = paidBy is null,
                },
                ct)).Row;
        }

        if (!payment.IsInitial)
        {
            await ReportUselessPaymentAsync(subscription, payment, contractOver: false, ct);
            return;
        }

        if (IsOver(subscription))
        {
            // Not the payment of a contract that ran and ended later, when its event is delivered again: that one came before
            // the end, or was (partly) given back with it.
            if (isNew || (payment.RefundedAmount == 0m && !(payment.PaidAt < (subscription.CanceledAt ?? subscription.CurrentPeriodEnd))))
            {
                await ReportUselessPaymentAsync(subscription, payment, contractOver: true, ct);
            }

            return;
        }

        var (start, end) = (payment.PeriodStart, payment.PeriodEnd);
        if (PrepaidYears.IsRefunded(payment))
        {
            // A year that was to start at once and never did is over; a deferred one is ended by the billing job.
            if (subscription.Status == SubscriptionStatus.PendingStart && (subscription.ServiceStartsAt is null || subscription.ServiceStartsAt <= now))
            {
                subscription.Status = SubscriptionStatus.Ended;
                subscription.CanceledAt ??= now;
                await store.UpdateSubscriptionAsync(subscription, ct);
            }

            return;
        }

        subscription.CurrentPeriodStart = start;
        subscription.CurrentPeriodEnd = end;
        subscription.PaymentMethodType = checkout.MethodType ?? subscription.PaymentMethodType;

        // Deferred start: paid now, access from ServiceStartsAt (by the clock, see PrepaidYears; the billing job records it, also
        // when the start has come by the time of a late redelivery).
        if (!onTrial && subscription.Status != SubscriptionStatus.Active && (start > now || subscription.ServiceStartsAt == start))
        {
            subscription.ServiceStartsAt = start;
            await SaveAsync(subscription, stored, ct);
            return;
        }

        if (onTrial)
        {
            subscription.CanceledAt = null; // a trial that had lapsed unpaid runs on
        }

        subscription.Status = SubscriptionStatus.Active;
        subscription.ServiceStartedAt ??= start <= now ? start : now;
        await SaveAsync(subscription, stored, ct);

        // After a trial the access continues without a gap: granted until the paid year's end right away.
        await access.GrantAsync(subscription, end, subscription.TrialEndsAt is null ? "prepaid" : "prepaid-trial-paid", ct);
    }

    /// <summary>
    /// Makes a payment that buys nothing visible to the admins, who give it back: one audit row
    /// (<c>billing.duplicate-payment</c>, <c>reason</c> = <c>year-already-paid</c> or <c>contract-over</c>) and one warning in
    /// the log per payment. The row decides: a repeated delivery finds it and is silent.
    /// </summary>
    private async Task ReportUselessPaymentAsync(Subscription subscription, SubscriptionPayment payment, bool contractOver, CancellationToken ct)
    {
        var written = await audit.WriteOnceAsync(
            new AuditEntry(
                null,
                AuditActions.BillingDuplicatePayment,
                "Subscription",
                subscription.Id.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["paymentId"] = payment.Id,
                    ["reason"] = contractOver ? "contract-over" : "year-already-paid",
                    ["userId"] = subscription.UserId,
                    ["amount"] = payment.AmountGross,
                    ["currency"] = payment.Currency,
                    ["paidAt"] = Utc.From(payment.PaidAt),
                })),
            ct,
            key: "paymentId");
        if (!written)
        {
            return;
        }

        if (contractOver)
        {
            LogPrepaidAfterEnd(logger, payment.Id, subscription.Id);
        }
        else
        {
            LogDuplicatePayment(logger, payment.Id, subscription.Id);
        }
    }

    /// <summary>
    /// When a newly paid prepaid year starts: after the free trial it pays for; else now, at the deferred start, or when
    /// another prepaid year of the account that still runs ends (the renewal link), so no paid day is lost.
    /// </summary>
    private async Task<DateTime> PrepaidStartAsync(Subscription subscription, DateTime now, CancellationToken ct)
    {
        if (subscription.TrialEndsAt is { } trialEnd)
        {
            return trialEnd > now ? trialEnd : now;
        }

        var start = subscription.ServiceStartsAt is { } startsAt && startsAt > now ? startsAt : now;
        var predecessorEnd = (await store.ListSubscriptionsAsync(subscription.UserId, ct))
            .Where(s => s.Id != subscription.Id && s.RenewalMode == RenewalMode.Prepaid && s.Status == SubscriptionStatus.Active
                && s.CurrentPeriodEnd is { } e && e > now)
            .Select(s => s.CurrentPeriodEnd)
            .Max();
        return predecessorEnd is { } previousEnd && previousEnd > start ? previousEnd : start;
    }

    // ------------------------------------------------------------------ Invoices

    /// <summary>
    /// <c>invoice.paid</c>: the payment row, the paid period on the subscription, the access. A delivery that finds the payment
    /// recorded already goes on with the next step, so an earlier one that stopped is finished; when nothing is missing it
    /// writes nothing. Events can come late: an invoice that ends before another paid one is recorded and moves nothing back,
    /// and one that was given back in full, or belongs to a subscription that is over, gives no access.
    /// </summary>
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

        // The paid-through point without this invoice (a redelivery of it is left out, so a retry decides the same way).
        var organization = BillingPlans.IsOrganization(subscription);
        var payments = await store.ListPaymentsAsync(subscription.Id, ct);
        var recorded = payments.Any(p => string.Equals(p.ProviderInvoiceId, invoice.InvoiceId, StringComparison.Ordinal));
        var others = payments.Where(p => !string.Equals(p.ProviderInvoiceId, invoice.InvoiceId, StringComparison.Ordinal)).ToList();
        var paidThrough = organization
            ? BusinessReads.PaidThrough(others, subscription.TrialEndsAt).End
            : others.Count > 0 ? others.Max(p => p.PeriodEnd) : subscription.TrialEndsAt;

        // A Business kitchen proration (charged at once since decision K) bills the rest of the current period: it never moves
        // the period. It ends within the known period, or — while a renewal is unpaid — it starts after the paid-through point
        // (a kitchen added during the unpaid period). Every other paid invoice starts the period it pays for.
        var midPeriod = organization
            && ((subscription.CurrentPeriodEnd is { } knownEnd && invoice.PeriodEnd <= knownEnd)
                || (paidThrough is { } paidEnd && invoice.PeriodStart > paidEnd));

        // The failed-payment state ends only when the unpaid money comes in: the failed invoice itself (a retry or the hosted
        // page), or an invoice that covers the unpaid period (it runs past the paid-through point and is no proration). A
        // proration paid meanwhile is recorded but neither clears the failure nor moves the period or the expiry. The failure is
        // cleared before the payment is recorded; so one that is open next to a recorded payment came later and stays.
        var failureOpen = subscription.PaymentFailedAt is not null || subscription.PaymentFailedInvoiceId is not null;
        if (failureOpen && !recorded && PaysOpenFailure(subscription, invoice, paidThrough, organization))
        {
            _ = BillingPlans.ClearPaymentFailure(subscription);
            await store.UpdateSubscriptionAsync(subscription, ct);
            failureOpen = false;
        }

        var payment = (await store.AddPaymentIfNewAsync(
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
                IsInitial = payments.Count == 0,
            },
            ct)).Row;

        if (subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn)
        {
            LogPaidAfterEnd(logger, subscription.Id, invoice.InvoiceId);
            return;
        }

        if (PrepaidYears.IsRefunded(payment))
        {
            return; // given back in full before this delivery: no access from it
        }

        // A personal invoice pays for time after everything that was paid before; one that does not is an old event that comes
        // late. (While a failure is open the first invoice after a trial must reach past the trial too.)
        var extends = paidThrough is null || (others.Count == 0 && !failureOpen) || invoice.PeriodEnd > paidThrough;
        if (organization ? failureOpen : !extends)
        {
            // Recorded only: the period, the plan end and BusinessExpiresAt stay put. With an open failure the failed renewal is
            // still unpaid.
            if (failureOpen)
            {
                LogPaidWhileFailureOpen(logger, invoice.InvoiceId, subscription.Id, subscription.PaymentFailedInvoiceId);
            }

            return;
        }

        var stored = RowState.Of(subscription);
        if (!midPeriod)
        {
            subscription.CurrentPeriodStart = invoice.PeriodStart;
            subscription.CurrentPeriodEnd = invoice.PeriodEnd;
        }

        subscription.ServiceStartedAt ??= invoice.PeriodStart <= now ? invoice.PeriodStart : now;
        subscription.PaymentMethodType = invoice.MethodType ?? subscription.PaymentMethodType;
        if (subscription.Status is SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing)
        {
            subscription.Status = SubscriptionStatus.Active;
        }

        await SaveAsync(subscription, stored, ct);
        if (organization)
        {
            await organizationSync.SyncAsync(subscription, ct);
            return;
        }

        // Period end + Billing:AccessGraceDays while it renews: a late SEPA debit or a payment retry does not cut access. A
        // cancelled subscription ends exactly at the period end; an ended one still revokes at once (customer.subscription.deleted).
        await access.GrantAsync(subscription, options.AccessUntil(subscription, invoice.PeriodEnd), payment.IsInitial ? "initial" : "renewal", ct);
    }

    /// <summary>
    /// True when a paid invoice settles the open payment failure of <paramref name="subscription"/>. Personal: the failed
    /// invoice, or any invoice that runs past the paid-through point (a personal subscription gets no proration invoices: a
    /// plan change takes effect at the renewal, without proration). Business: an invoice that starts at or before the
    /// paid-through point and is either the failed invoice (also a failed kitchen proration inside the paid time) or runs
    /// past that point (the unpaid renewal). A kitchen proration that starts after the paid-through point lies inside the
    /// unpaid period — some renewal is still unpaid — so it settles nothing, even when it was the last invoice that failed.
    /// With no paid-through point (nothing paid, no trial) every paid invoice settles it.
    /// </summary>
    private static bool PaysOpenFailure(Subscription subscription, InvoiceSnapshot invoice, DateTime? paidThrough, bool organization)
    {
        if (paidThrough is not { } through)
        {
            return true;
        }

        var isFailedInvoice = string.Equals(subscription.PaymentFailedInvoiceId, invoice.InvoiceId, StringComparison.Ordinal);
        if (!organization)
        {
            return isFailedInvoice || invoice.PeriodEnd > through;
        }

        return invoice.PeriodStart <= through && (isFailedInvoice || invoice.PeriodEnd > through);
    }

    /// <summary>
    /// <c>invoice.payment_failed</c>: the invoice is read back from the provider (a late event for an invoice that is paid by
    /// now does nothing). The subscription it bills (personal or Business; built from the provider metadata when its own
    /// events are late) gets <c>PaymentFailedAt</c> (kept from the first failure while the subscription waits for a payment)
    /// and <c>PaymentFailedInvoiceId</c>. A new failed invoice is audited (<c>billing.payment-failed</c>) and e-mailed once
    /// (amount, retry, the hosted pay link); a retry of the same invoice changes nothing. Access is never cut here.
    /// <para>
    /// The invoice id on the row is what a repeated delivery stops at. So the audit row and everything the e-mail needs come
    /// before that save, and only the send itself comes after it: the e-mail can get lost when the process dies in between, but
    /// it never goes out twice.
    /// </para>
    /// </summary>
    private async Task OnInvoicePaymentFailedAsync(PaymentEvent evt, DateTime now, CancellationToken ct)
    {
        LogInvoicePaymentFailed(logger, evt.ObjectId);
        var invoice = await gateway.GetInvoiceAsync(Require(evt.ObjectId), ct)
            ?? throw new InvalidOperationException("The provider does not know the invoice yet.");
        if (invoice.ProviderSubscriptionId is null || invoice.Paid)
        {
            return; // not a subscription invoice, or paid meanwhile (out-of-order delivery)
        }

        var subscription = await FindOrBuildSubscriptionAsync(invoice.ProviderSubscriptionId, now, ct);
        if (subscription is null
            || subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn
            || string.Equals(subscription.PaymentFailedInvoiceId, invoice.InvoiceId, StringComparison.Ordinal)
            || await store.FindPaymentByProviderInvoiceIdAsync(invoice.InvoiceId, ct) is not null)
        {
            return; // unknown or over, a provider retry of the invoice already handled, or already recorded as paid
        }

        await holders.FollowAsync(subscription, ct); // the e-mail goes to a live Owner
        subscription.PaymentFailedAt ??= now;
        subscription.PaymentFailedInvoiceId = Truncate(invoice.InvoiceId, 128);
        var notice = await access.PreparePaymentFailedAsync(
            subscription, invoice.AmountGross, invoice.Currency, BillingPlans.SafePayUrl(invoice.HostedUrl), ct);
        await audit.WriteOnceAsync(
            new AuditEntry(
                null,
                AuditActions.BillingPaymentFailed,
                "Subscription",
                subscription.Id.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["invoiceId"] = invoice.InvoiceId,
                    ["amount"] = invoice.AmountGross,
                    ["currency"] = invoice.Currency,
                    ["organizationId"] = subscription.OrganizationId,
                    ["paymentFailedAt"] = Utc.From(subscription.PaymentFailedAt),
                })),
            ct,
            key: "invoiceId");
        await store.UpdateSubscriptionAsync(subscription, ct);
        if (notice is not null)
        {
            await access.SendPaymentFailedAsync(subscription, notice, ct);
        }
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
                await EndAsync(subscription, now, ct);
            }

            return;
        }

        var stored = RowState.Of(subscription);
        if (snapshot is { Tier: { } tier, Period: { } period } && tier != BillingTier.Business)
        {
            subscription.Tier = tier;
            subscription.Period = period;
        }

        if (ended)
        {
            await EndAsync(subscription, snapshot?.CanceledAt ?? snapshot?.EndedAt ?? now, ct);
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

        await SaveAsync(subscription, stored, ct);
        if (subscription.CurrentPeriodEnd is { } periodEnd)
        {
            // Stopped (e.g. in the provider's portal): access ends exactly at the period end; turned back on: the grace returns.
            // Compared on every update, not only when the row just changed: an earlier delivery may have stopped after that save.
            await access.AdjustAccessEndAsync(subscription, options.AccessUntil(subscription, periodEnd), RenewalReason(subscription), ct);
        }
    }

    /// <summary>
    /// <c>customer.subscription.trial_will_end</c>: e-mails the trial end, the amount that will be charged then (list price of
    /// the row's region × quantity: VAT included for Pro / Premium, excluded for Business) and how to cancel. Nothing is sent when the trial was cancelled already or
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

        await holders.FollowAsync(subscription, ct); // the e-mail goes to a live Owner
        var amount = plans.PricesFor(subscription.Region).For(subscription.Tier, subscription.Period) * Math.Max(1, subscription.Quantity);
        await access.SendTrialEndingAsync(subscription, trialEnd.Value, amount, plans.Currency, ct);
    }

    /// <summary>
    /// The stored subscription of a provider subscription, or — when its checkout event has not arrived yet — one built from
    /// the provider subscription's metadata: for Business, straight from it (organization + Owner); else through the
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment {PaymentId} pays for the prepaid year of subscription {SubscriptionId} a second time: recorded only, give it back")]
    private static partial void LogDuplicatePayment(ILogger logger, Guid paymentId, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment {PaymentId} came after the prepaid contract {SubscriptionId} was over: recorded only, no access, give it back")]
    private static partial void LogPrepaidAfterEnd(ILogger logger, Guid paymentId, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payment webhook {EventType} {EventId} failed; the provider will retry")]
    private static partial void LogEventFailed(ILogger logger, Exception exception, string eventType, string eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checkout {CheckoutId} has no matching consent; ignored")]
    private static partial void LogNotOurs(ILogger logger, string checkoutId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invoice {InvoiceId} was paid after subscription {SubscriptionId} ended; no access granted (refund in admin)")]
    private static partial void LogPaidAfterEnd(ILogger logger, Guid subscriptionId, string invoiceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Invoice {InvoiceId} of subscription {SubscriptionId} was paid while failed invoice {FailedInvoiceId} is still unpaid; payment recorded, failure, period and expiry kept")]
    private static partial void LogPaidWhileFailureOpen(ILogger logger, string invoiceId, Guid subscriptionId, string? failedInvoiceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Invoice {InvoiceId} payment failed; the provider retries")]
    private static partial void LogInvoicePaymentFailed(ILogger logger, string? invoiceId);
}
