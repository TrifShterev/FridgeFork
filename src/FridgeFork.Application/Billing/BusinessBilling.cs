using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

// ---------------------------------------------------------------- Contracts

/// <summary>
/// A Business offer to e-mail (<c>POST /api/v1/admin/organizations/{id}/business-checkout</c>, SuperAdmin).
/// </summary>
/// <param name="Kitchens">Paid kitchens (the Stripe quantity), 1–500.</param>
/// <param name="Period"><c>monthly</c> or <c>yearly</c>.</param>
/// <param name="CompanyAdminUserId">
/// Which Owner of the organization gets the link (and buys); null = the first live one by e-mail.
/// </param>
public sealed record BusinessCheckoutRequest(int Kitchens, BillingPeriod Period, Guid? CompanyAdminUserId = null);

/// <summary>New paid kitchens (<c>PUT /api/v1/admin/organizations/{id}/business-kitchens</c>, SuperAdmin).</summary>
/// <param name="Kitchens">
/// 1–500. More kitchens: the prorated difference for the rest of the period is invoiced and charged at once (nothing during
/// the free trial). Fewer: a credit on the next invoice (no refund).
/// </param>
public sealed record BusinessKitchensRequest(int Kitchens);

/// <summary>The Business limits.</summary>
public static class BusinessLimits
{
    /// <summary>The fewest paid kitchens.</summary>
    public const int MinKitchens = 1;

    /// <summary>The most paid kitchens.</summary>
    public const int MaxKitchens = 500;
}

/// <summary>Rules for <see cref="BusinessCheckoutRequest"/>.</summary>
public sealed class BusinessCheckoutRequestValidator : AbstractValidator<BusinessCheckoutRequest>
{
    public BusinessCheckoutRequestValidator()
    {
        RuleFor(r => r.Kitchens).InclusiveBetween(BusinessLimits.MinKitchens, BusinessLimits.MaxKitchens);
        RuleFor(r => r.Period).IsInEnum();
        RuleFor(r => r.CompanyAdminUserId).NotEqual(Guid.Empty).When(r => r.CompanyAdminUserId is not null);
    }
}

/// <summary>Rules for <see cref="BusinessKitchensRequest"/>.</summary>
public sealed class BusinessKitchensRequestValidator : AbstractValidator<BusinessKitchensRequest>
{
    public BusinessKitchensRequestValidator()
    {
        RuleFor(r => r.Kitchens).InclusiveBetween(BusinessLimits.MinKitchens, BusinessLimits.MaxKitchens);
    }
}

/// <summary>The e-mailed Business offer.</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="CompanyAdminUserId">The Owner the link was sent to.</param>
/// <param name="CompanyAdminEmail">… and their e-mail.</param>
/// <param name="Kitchens">Paid kitchens.</param>
/// <param name="Period"><c>monthly</c> or <c>yearly</c>.</param>
/// <param name="Region">The price list (from the organization's country: <c>BG</c> → <c>bulgaria</c>, else <c>europe</c>).</param>
/// <param name="UnitNet">
/// The list price of one kitchen per period, <b>excl. VAT</b> (Business prices are net: VAT is added where it applies, e.g.
/// Finland 25.5 %; an EU company with a valid VAT id pays no VAT, reverse charge). Show it as "excl. VAT".
/// </param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="TrialDays">The free trial of this offer, or 0 (the organization had a Business trial before).</param>
/// <param name="CheckoutUrl">The signed link (also usable by the SuperAdmin to forward it).</param>
/// <param name="ExpiresAt">When the link stops working (UTC).</param>
/// <param name="EmailSent">False when the e-mail could not be sent (forward <paramref name="CheckoutUrl"/> by hand).</param>
public sealed record BusinessCheckoutLinkDto(
    Guid OrganizationId,
    Guid CompanyAdminUserId,
    string CompanyAdminEmail,
    int Kitchens,
    BillingPeriod Period,
    PriceRegion Region,
    decimal UnitNet,
    string Currency,
    int TrialDays,
    string CheckoutUrl,
    DateTimeOffset ExpiresAt,
    bool EmailSent);

/// <summary>An organization's Business plan and subscription (<c>GET /company/business</c>, <c>/admin/organizations/{id}/business</c>).</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="Plan"><c>none</c> or <c>business</c>.</param>
/// <param name="Kitchens">Paid kitchens, or null.</param>
/// <param name="BusinessExpiresAt">
/// When the Business access ends (UTC): trial or period end + the late-payment grace while it renews, exactly the trial or
/// period end once cancelled; or null.
/// </param>
/// <param name="Active">True while the Business access runs (<paramref name="BusinessExpiresAt"/> in the future).</param>
/// <param name="SubscriptionId">The current (else the newest) Business subscription, or null when there never was one.</param>
/// <param name="Status">
/// Its status (<c>trialing</c>, <c>active</c>, <c>cancelAtPeriodEnd</c>, <c>ended</c>, …), or null. It follows the clock: a trial
/// whose end has passed is <c>active</c> (see <paramref name="PaymentFailedAt"/> for a failed first charge), never
/// <c>trialing</c>.
/// </param>
/// <param name="Period"><c>monthly</c> or <c>yearly</c>, or null.</param>
/// <param name="TrialEndsAt">
/// When the free trial ends (UTC), only while the trial still runs (status <c>trialing</c>, or <c>cancelAtPeriodEnd</c>
/// cancelled during the trial, and the trial end still ahead); null otherwise, also once the trial ended early and the
/// subscription is <c>active</c>. Show "Trial ends …" only when it is set.
/// </param>
/// <param name="CurrentPeriodEnd">The end of the current period (UTC), or null.</param>
/// <param name="NextAmount">
/// What the next invoice will charge (the total, VAT included where it applies) when it renews, else null. Business prices
/// are <b>net</b> (VAT-exclusive): when the provider's preview of the next invoice is available, this is its real total
/// (the customer's VAT, or none with reverse charge, and pending kitchen credits included) and
/// <paramref name="NextVatAmount"/> is set. When the preview is not available <paramref name="NextVatAmount"/> is null and
/// this equals <paramref name="NextAmountNet"/> (list price × kitchens): show it as "excl. VAT" then.
/// </param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="CancelAtPeriodEnd">
/// True when it is cancelled and ends at <paramref name="CurrentPeriodEnd"/> without renewing. Until then no new checkout link can
/// be sent (409 <c>business-subscription-ending</c>).
/// </param>
/// <param name="ReverseCharge">
/// True when the latest paid invoice of this subscription charged money but no VAT (EU reverse charge for a company with a
/// valid VAT id, or no VAT due in its country): the next charge is expected without VAT too. False before the first paid
/// invoice (e.g. during the trial) and when VAT was charged.
/// </param>
/// <param name="NextAmountNet">The next charge without VAT (when it renews), else null.</param>
/// <param name="NextVatAmount">
/// The VAT of the next charge from the provider's preview (0 with reverse charge), or null when it is not known (no
/// preview): then say "excl. VAT; VAT is added where it applies".
/// </param>
/// <param name="PaymentFailedAt">
/// When a charge of the running Business subscription failed (UTC; the first failure while it waits for a payment), or
/// null. The provider retries automatically and access continues; show the failed-payment message with
/// <paramref name="PayInvoiceUrl"/>. Cleared when the invoice is paid or the subscription ends.
/// </param>
/// <param name="PayInvoiceUrl">
/// While <paramref name="PaymentFailedAt"/> is set: the provider's hosted page (https) where the open invoice can be paid
/// with another card; else null (also when the provider did not answer). Open it as an external link.
/// </param>
/// <param name="OwnerUserId">
/// The Owner who holds the subscription and gets its payment e-mails. Null when its holder is not an Owner with a live account
/// any more, or there is no subscription. Null with a running subscription means nobody looks after it: name an Owner.
/// </param>
/// <param name="OwnerEmail">… and their e-mail (null together with <paramref name="OwnerUserId"/>).</param>
public sealed record BusinessSubscriptionDto(
    Guid OrganizationId,
    OrganizationPlan Plan,
    int? Kitchens,
    DateTimeOffset? BusinessExpiresAt,
    bool Active,
    Guid? SubscriptionId,
    SubscriptionStatus? Status,
    BillingPeriod? Period,
    DateTimeOffset? TrialEndsAt,
    DateTimeOffset? CurrentPeriodEnd,
    decimal? NextAmount,
    string Currency,
    bool CancelAtPeriodEnd,
    bool ReverseCharge,
    decimal? NextAmountNet = null,
    decimal? NextVatAmount = null,
    DateTimeOffset? PaymentFailedAt = null,
    string? PayInvoiceUrl = null,
    Guid? OwnerUserId = null,
    string? OwnerEmail = null);

/// <summary>Where <c>GET /billing/business-checkout</c> sends the browser.</summary>
/// <param name="Location">The provider's checkout page, or the web app's company page explaining what went wrong.</param>
/// <param name="Failure">
/// Null on success; else <c>invalid</c>, <c>unavailable</c>, <c>already-subscribed</c> or <c>subscription-ending</c> (the
/// present subscription is cancelled but still runs until its period end: the company needs a new link after that).
/// </param>
public sealed record BusinessCheckoutLinkResult(Uri Location, string? Failure);

/// <summary>
/// 409 <c>business-subscription-ending</c>: the organization's Business subscription is cancelled but still runs, so there is no
/// second one yet. Carries when it ends.
/// </summary>
public sealed class BusinessSubscriptionEndingException : Exception
{
    private const string Text = "The organization's Business subscription is cancelled but still runs.";

    public BusinessSubscriptionEndingException(DateTime? endsAtUtc)
        : base(Text)
    {
        EndsAtUtc = endsAtUtc;
    }

    public BusinessSubscriptionEndingException()
        : base(Text)
    {
    }

    public BusinessSubscriptionEndingException(string message)
        : base(message)
    {
    }

    public BusinessSubscriptionEndingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>When the present subscription ends (UTC): a new link can be sent after it. Null when it is not known.</summary>
    public DateTime? EndsAtUtc { get; }
}

// ---------------------------------------------------------------- Sync (webhook side)

/// <summary>
/// Copies a Business subscription's state onto its organization (the subscription is the source of truth):
/// <c>Plan</c> = Business, <c>BusinessKitchens</c> = quantity, <c>BusinessExpiresAt</c> = trial or period end +
/// <c>Billing:AccessGraceDays</c> while it renews (exactly the trial or period end once cancelled; never later than the
/// stored value while a failed payment is open). Paid kitchens are not user seats: an Owner's <c>CompanyUserLimit</c>
/// is set by the SuperAdmin alone and never changes here. An ended subscription
/// keeps the plan and lets the access lapse (the expiry is never extended, and is cut to now), unless another Business
/// subscription of the organization runs: then that one counts. An incomplete one (no
/// payment yet, no trial) changes nothing but the holder: every call first sees to it that a live Owner holds the rows
/// (<see cref="BusinessHolderSync"/>). Organization rows never go through <see cref="SubscriptionAccess"/>: no personal
/// role is granted or revoked. Audited (<c>organizations.business-plan-synced</c>) when something changed.
/// <para>
/// Repeatable: it compares before it writes. The audit row comes first and the plan last, because after the plan is saved a
/// repeated call finds nothing to do.
/// </para>
/// </summary>
public sealed partial class OrganizationBillingSync(
    IOrganizationStore organizations,
    IBillingStore store,
    BusinessHolderSync holders,
    BillingAudit audit,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<OrganizationBillingSync> logger)
{
    public async Task SyncAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        await holders.FollowAsync(subscription, cancellationToken);
        if (subscription.OrganizationId is not { } organizationId || subscription.Status == SubscriptionStatus.PendingStart)
        {
            return;
        }

        var detail = await organizations.GetAsync(organizationId, cancellationToken);
        if (detail is null)
        {
            LogOrganizationMissing(logger, subscription.Id, organizationId);
            return;
        }

        // The end of an old subscription can be reported after a new one has started.
        if (subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn
            && (await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken))
                .FirstOrDefault(s => s.Id != subscription.Id && BillingPlans.IsRunning(s.Status) && s.Status != SubscriptionStatus.PendingStart) is { } running)
        {
            subscription = running;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var ended = subscription.Status is SubscriptionStatus.Ended or SubscriptionStatus.Withdrawn;
        var kitchens = Math.Clamp(subscription.Quantity, BusinessLimits.MinKitchens, BusinessLimits.MaxKitchens);
        DateTime? expires;
        if (ended)
        {
            expires = detail.BusinessExpiresAt is { } stored && stored < now ? stored : now;
            kitchens = detail.BusinessKitchens ?? kitchens;
        }
        else
        {
            // + grace only while it renews: a cancelled subscription (also a cancelled trial) ends exactly at the period end.
            var end = subscription.CurrentPeriodEnd ?? subscription.TrialEndsAt;
            expires = end is { } e ? options.AccessUntil(subscription, e) : detail.BusinessExpiresAt;

            // A failed payment is open: nothing was paid for a new period, so the expiry never moves forward (a cancellation
            // may still shorten it). invoice.paid clears the failure first, and then the normal extension applies.
            if (BillingPlans.OpenPaymentFailure(subscription) is not null
                && detail.BusinessExpiresAt is { } current && expires is { } next && next > current)
            {
                expires = current;
            }
        }

        if (detail.Plan == OrganizationPlan.Business && detail.BusinessKitchens == kitchens && detail.BusinessExpiresAt == expires)
        {
            return;
        }

        await audit.WriteUnlessLatestAsync(
            new AuditEntry(
                null,
                AuditActions.BusinessPlanSynced,
                "Organization",
                organizationId.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["subscriptionId"] = subscription.Id,
                    ["status"] = JsonNamingPolicy.CamelCase.ConvertName(subscription.Status.ToString()),
                    ["kitchensBefore"] = detail.BusinessKitchens,
                    ["kitchens"] = kitchens,
                    ["businessExpiresAtBefore"] = Utc.From(detail.BusinessExpiresAt),
                    ["businessExpiresAt"] = Utc.From(expires),
                    ["companyAdminId"] = subscription.UserId,
                })),
            cancellationToken,
            except: ended ? "businessExpiresAt" : null); // an end is cut to the current time: a repeat must not look like another end
        _ = await organizations.SetBusinessPlanAsync(
            new OrganizationBusinessUpdate(organizationId, OrganizationPlan.Business, kitchens, expires, now), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Business subscription {SubscriptionId} names organization {OrganizationId}, which does not exist; not synced")]
    private static partial void LogOrganizationMissing(ILogger logger, Guid subscriptionId, Guid organizationId);
}

/// <summary>Reads shared by the Business handlers.</summary>
internal static class BusinessReads
{
    /// <summary>The organization's running Business subscription (newest first), or null.</summary>
    public static async Task<Subscription?> RunningAsync(IBillingStore store, Guid organizationId, CancellationToken cancellationToken) =>
        (await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken))
            .Where(s => BillingPlans.IsRunning(s.Status))
            .OrderByDescending(s => s.ContractConcludedAt)
            .FirstOrDefault();

    /// <summary>
    /// True when every one of the organization's running subscriptions is cancelled already and only runs until its period (or
    /// trial) end: a new one is then refused until that end, not for good.
    /// </summary>
    public static bool AllEnding(IReadOnlyCollection<Subscription> running) =>
        running.Count > 0 && running.All(s => s.Status == SubscriptionStatus.CancelAtPeriodEnd);

    /// <summary>
    /// True while the provider's current period is not paid: a failed payment is open on the row
    /// (<see cref="BillingPlans.OpenPaymentFailure"/>) or the provider reports the subscription past due (whichever webhook
    /// arrives first). The provider has already moved the period on, but nothing was paid for it.
    /// </summary>
    public static bool PeriodUnpaid(Subscription subscription, SubscriptionSnapshot snapshot) =>
        snapshot.Status == ProviderSubscriptionStatus.PastDue || BillingPlans.OpenPaymentFailure(subscription) is not null;

    /// <summary>
    /// The paid-through point of a Business subscription: the unbroken chain of paid periods from the trial end
    /// (<paramref name="trialEnd"/>; else from the earliest payment). A payment counts when its period starts at or before the
    /// chain's end, so a kitchen proration paid inside the paid time changes nothing, and one paid while a renewal is unpaid
    /// (it starts after the paid-through point) never moves the point on. <c>Start</c> is the start of the period that
    /// reaches the point (null when only the trial does). Both null when nothing is paid and there was no trial.
    /// </summary>
    /// <remarks>
    /// A renewal starts exactly where the previous period ended (Stripe advances the billing anchor). A gap in the chain
    /// would need the provider to leave an unpaid renewal behind and bill the next one; FridgeFork's provider setting cancels
    /// the subscription when the retries give up instead.
    /// </remarks>
    public static (DateTime? Start, DateTime? End) PaidThrough(IEnumerable<SubscriptionPayment> payments, DateTime? trialEnd)
    {
        ArgumentNullException.ThrowIfNull(payments);
        DateTime? start = null;
        var through = trialEnd;
        foreach (var payment in payments.OrderBy(p => p.PeriodStart).ThenByDescending(p => p.PeriodEnd))
        {
            if (through is null || (payment.PeriodStart <= through && payment.PeriodEnd > through))
            {
                start = payment.PeriodStart;
                through = payment.PeriodEnd;
            }
        }

        return (start, through);
    }

    /// <summary>
    /// Copies the provider's current period (or the trial end while trialing) onto a Business row, which
    /// <see cref="OrganizationBillingSync"/> turns into <c>BusinessExpiresAt</c>. While the period is unpaid
    /// (<see cref="PeriodUnpaid"/>) the row keeps the paid-through point instead (<see cref="PaidThrough"/>: the end of the
    /// paid periods, else the trial end; a kitchen proration paid meanwhile does not count), so an unpaid renewal never
    /// extends the organization. A period copied before the payment failed
    /// (the provider moves the period when it opens the renewal invoice) is pulled back to that point; only
    /// <c>invoice.paid</c> moves it on.
    /// </summary>
    public static async Task ApplyProviderPeriodAsync(
        IBillingStore store, Subscription subscription, SubscriptionSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!PeriodUnpaid(subscription, snapshot))
        {
            subscription.CurrentPeriodStart = snapshot.CurrentPeriodStart ?? subscription.CurrentPeriodStart;
            subscription.CurrentPeriodEnd = snapshot.Status == ProviderSubscriptionStatus.Trialing && snapshot.TrialEnd is { } trialEnd
                ? trialEnd
                : snapshot.CurrentPeriodEnd ?? subscription.CurrentPeriodEnd;
            return;
        }

        var payments = await store.ListPaymentsAsync(subscription.Id, cancellationToken);
        var (paidStart, paidThrough) = PaidThrough(payments, subscription.TrialEndsAt ?? snapshot.TrialEnd);
        if (paidThrough is { } through)
        {
            if (subscription.CurrentPeriodEnd is null || subscription.CurrentPeriodEnd > through)
            {
                subscription.CurrentPeriodEnd = through;
                if (paidStart is { } start)
                {
                    subscription.CurrentPeriodStart = start;
                }
            }
        }
        else if (subscription.CurrentPeriodEnd is null && snapshot.Status == ProviderSubscriptionStatus.PastDue)
        {
            // A row built while past due with nothing recorded yet: the unpaid period starts where the paid one ended.
            subscription.CurrentPeriodEnd = snapshot.CurrentPeriodStart;
        }
    }

    /// <summary>
    /// The organization's Business plan with its current (else newest) subscription. The next charge comes from the
    /// provider's preview of the next invoice (real VAT) when <paramref name="gateway"/> can give one, else the net list price
    /// × kitchens; the pay link of a failed invoice is read from the provider only while a failure is open.
    /// <paramref name="changed"/> is the row a handler has just changed: it counts instead of the stored one, which is still the
    /// old one when the change is left to the provider's event (<see cref="SubscriptionWrites"/>).
    /// </summary>
    public static async Task<BusinessSubscriptionDto> DtoAsync(
        IOrganizationStore organizations,
        IBillingStore store,
        PlansOptions plans,
        Guid organizationId,
        DateTime nowUtc,
        CancellationToken cancellationToken,
        IPaymentGateway? gateway = null,
        Subscription? changed = null)
    {
        var detail = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var stored = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        var all = changed is null ? stored : [.. stored.Select(s => s.Id == changed.Id ? changed : s)];
        var current = BusinessHolder.Current(all);
        var owner = current is null ? null : detail.CompanyAdmins.FirstOrDefault(a => a.UserId == current.UserId && !a.IsDeleted);
        var renews = current is { Status: SubscriptionStatus.Active or SubscriptionStatus.Trialing or SubscriptionStatus.PendingStart };
        var lastPaid = current is null
            ? null
            : (await store.ListPaymentsAsync(current.Id, cancellationToken))
                .Where(p => p.AmountGross > 0m)
                .OrderByDescending(p => p.PaidAt)
                .FirstOrDefault();

        decimal? nextNet = null, nextVat = null, next = null;
        if (renews)
        {
            // Business prices are net: the list price × kitchens, plus the VAT the provider will charge (when it can preview it).
            nextNet = plans.PricesFor(current!.Region).For(BillingTier.Business, current.Period) * Math.Max(1, current.Quantity);
            next = nextNet;
            if (gateway is not null && current.ProviderSubscriptionId is { } providerSubscriptionId
                && await PreviewAsync(gateway, providerSubscriptionId, cancellationToken) is { } preview)
            {
                nextNet = preview.AmountNet;
                nextVat = preview.Vat;
                next = preview.AmountGross;
            }
        }

        var payInvoiceUrl = gateway is not null && current is not null
            ? await SubscriptionMapping.PayInvoiceUrlAsync(gateway, current, cancellationToken)
            : null;
        return new BusinessSubscriptionDto(
            organizationId,
            detail.Plan,
            detail.BusinessKitchens,
            Utc.From(detail.BusinessExpiresAt),
            BusinessAccess.IsActive(detail.Plan, detail.IsActive, Utc.From(detail.BusinessExpiresAt), new DateTimeOffset(nowUtc, TimeSpan.Zero)),
            current?.Id,
            current is null ? null : PrepaidYears.StateOf(current, initialPayment: null, nowUtc).Status,
            current?.Period,
            Utc.From(current is not null && InTrial(current, nowUtc) ? current.TrialEndsAt : null),
            Utc.From(current?.CurrentPeriodEnd),
            next,
            plans.Currency,
            current?.Status == SubscriptionStatus.CancelAtPeriodEnd,
            lastPaid is { Vat: 0m },
            nextNet,
            nextVat,
            Utc.From(current is null ? null : BillingPlans.OpenPaymentFailure(current)),
            payInvoiceUrl,
            owner?.UserId,
            owner?.Email);
    }

    /// <summary>The provider's preview of the next invoice, or null when it has none or does not answer (the page still loads).</summary>
    private static async Task<InvoiceSnapshot?> PreviewAsync(IPaymentGateway gateway, string providerSubscriptionId, CancellationToken cancellationToken)
    {
        try
        {
            return await gateway.PreviewNextInvoiceAsync(providerSubscriptionId, cancellationToken);
        }
        catch (PaymentProviderException)
        {
            return null;
        }
    }

    /// <summary>
    /// The free trial still runs (<see cref="BillingPlans.InFreeTrial"/>) and the subscription is trialing or was cancelled
    /// during the trial.
    /// </summary>
    private static bool InTrial(Subscription subscription, DateTime nowUtc) =>
        subscription.Status is SubscriptionStatus.Trialing or SubscriptionStatus.CancelAtPeriodEnd
        && BillingPlans.InFreeTrial(subscription, nowUtc);

    /// <summary>
    /// The organization's customer at <paramref name="provider"/> from its subscriptions, newest first, or null (never one from
    /// another provider).
    /// </summary>
    public static string? CustomerIdOf(IReadOnlyList<Subscription> history, PaymentProvider provider) =>
        history.Where(s => s.Provider == provider).Select(s => s.ProviderCustomerId).FirstOrDefault(c => c is not null);

    /// <summary>The e-mail language of an Owner: their own, else the organization's country language, else English.</summary>
    public static Language LanguageFor(UserAccount? account, string? countryCode) =>
        account?.PreferredLanguage
        ?? (string.Equals(countryCode, "BG", StringComparison.OrdinalIgnoreCase) ? Language.Bg
            : string.Equals(countryCode, "FI", StringComparison.OrdinalIgnoreCase) ? Language.Fi
            : Language.En);
}

// ---------------------------------------------------------------- Admin handlers

/// <summary>
/// Use case (SuperAdmin): e-mail an organization's Owner a signed Business checkout link
/// (<c>GET /billing/business-checkout?token=…</c>, valid <c>Billing:BusinessCheckoutLinkDays</c> = 14 days) for
/// <c>kitchens</c> × the per-kitchen price of the organization's region and <c>period</c>, with the free trial when the
/// organization never had a Business trial, and the onboarding-fee note (invoiced separately, never part of checkout).
/// 404 unknown organization; 409 <c>organization-inactive</c>, <c>no-company-admin</c>, <c>business-subscription-exists</c>, or
/// <c>business-subscription-ending</c> (with the end date) when the running subscription is cancelled already; 403 <c>feature-disabled</c> while <c>Billing:CheckoutEnabled</c> is off. Audited (<c>organizations.business-checkout-sent</c>).
/// </summary>
public sealed partial class SendBusinessCheckoutHandler(
    IOrganizationStore organizations,
    IBillingStore store,
    IUserAccounts accounts,
    IBusinessCheckoutTokens tokens,
    IEmailSender email,
    IAuditLogWriter audit,
    ICurrentUser caller,
    BillingOptions options,
    PlansOptions plans,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<SendBusinessCheckoutHandler> logger)
{
    /// <summary>The Business checkout link's path at the API (<see cref="AppOptions.NormalizedApiBaseUrl"/>).</summary>
    public const string LinkPath = "/api/v1/billing/business-checkout";

    public async Task<BusinessCheckoutLinkDto> HandleAsync(Guid organizationId, BusinessCheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        CheckoutGuards.RequireEnabled(options);
        var apiBaseUrl = app.NormalizedApiBaseUrl()
            ?? throw new InvalidOperationException("App:PublicApiBaseUrl or App:PublicWebBaseUrl is required for the Business checkout link.");
        var detail = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        if (!detail.IsActive)
        {
            throw new StateConflictException(BillingProblemCodes.OrganizationInactive, "The organization is deactivated.");
        }

        var admin = detail.CompanyAdmins
            .Where(a => !a.IsDeleted && (request.CompanyAdminUserId is null || a.UserId == request.CompanyAdminUserId))
            .OrderBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? throw new StateConflictException(BillingProblemCodes.NoCompanyAdmin, "The organization has no live Owner to send the link to.");
        var account = await accounts.FindByIdAsync(admin.UserId, cancellationToken)
            ?? throw new StateConflictException(BillingProblemCodes.NoCompanyAdmin, "The Owner's account is gone.");

        var history = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        var running = history.Where(s => BillingPlans.IsRunning(s.Status)).ToList();
        if (running.Count > 0)
        {
            if (BusinessReads.AllEnding(running))
            {
                throw new BusinessSubscriptionEndingException(running.Max(s => s.CurrentPeriodEnd) ?? detail.BusinessExpiresAt);
            }

            throw new StateConflictException(BillingProblemCodes.BusinessSubscriptionExists, "The organization already has a running Business subscription.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var region = plans.RegionForCountry(detail.CountryCode);
        var trialDays = plans.TrialDays > 0 && !history.Any(s => s.TrialEndsAt is not null) ? plans.TrialDays : 0;
        var expires = now.AddDays(Math.Clamp(options.BusinessCheckoutLinkDays, 1, 60));
        var token = tokens.Issue(new BusinessCheckoutClaims(organizationId, admin.UserId, request.Kitchens, request.Period), expires);
        var url = $"{apiBaseUrl}{LinkPath}?token={Uri.EscapeDataString(token)}";
        var unit = plans.PricesFor(region).For(BillingTier.Business, request.Period);
        var language = BusinessReads.LanguageFor(account, detail.CountryCode);

        var sent = true;
        try
        {
            await email.SendAsync(
                BusinessCheckoutEmail.Create(
                    account.Email,
                    language,
                    new BusinessOffer(
                        detail.Name, request.Kitchens, request.Period, unit, plans.Currency, trialDays, url, expires, options.Withdrawal.ResolveTimeZone(),
                        VatNumberKnown: detail.VatNumber is not null)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEmailFailed(logger, ex, organizationId);
            sent = false;
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.BusinessCheckoutSent,
                "Organization",
                organizationId.ToString(),
                actor.Ip,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["companyAdminId"] = admin.UserId,
                    ["kitchens"] = request.Kitchens,
                    ["period"] = JsonNamingPolicy.CamelCase.ConvertName(request.Period.ToString()),
                    ["region"] = JsonNamingPolicy.CamelCase.ConvertName(region.ToString()),
                    ["trialDays"] = trialDays,
                    ["expiresAt"] = Utc.From(expires),
                    ["emailSent"] = sent,
                })),
            cancellationToken);

        return new BusinessCheckoutLinkDto(
            organizationId, admin.UserId, account.Email, request.Kitchens, request.Period, region, unit, plans.Currency, trialDays, url, Utc.From(expires), sent);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The Business checkout e-mail for organization {OrganizationId} could not be sent")]
    private static partial void LogEmailFailed(ILogger logger, Exception exception, Guid organizationId);
}

/// <summary>
/// Use case (SuperAdmin): change the paid kitchens of the organization's running Business subscription. The provider
/// prorates for the rest of the period: more kitchens are invoiced and charged at once (decision K; a failed charge follows
/// the failed-payment flow), fewer become a credit on the next invoice. The organization's kitchens follow; no Owner's
/// user limit changes (kitchens are not user seats). 409 <c>no-business-subscription</c>.
/// Audited (<c>organizations.business-kitchens-changed</c>, <c>from</c> and <c>to</c>). A webhook at the same moment is never
/// undone (<see cref="SubscriptionWrites"/>); a subscription that is over by then stays as it is.
/// </summary>
public sealed class SetBusinessKitchensHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IOrganizationStore organizations,
    SubscriptionWrites writes,
    OrganizationBillingSync sync,
    IAuditLogWriter audit,
    ICurrentUser caller,
    PlansOptions plans,
    TimeProvider timeProvider)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(Guid organizationId, BusinessKitchensRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        _ = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var subscription = await BusinessReads.RunningAsync(store, organizationId, cancellationToken);
        if (subscription?.ProviderSubscriptionId is null || subscription.Status == SubscriptionStatus.PendingStart)
        {
            throw new StateConflictException(BillingProblemCodes.NoBusinessSubscription, "The organization has no running Business subscription.");
        }

        var from = subscription.Quantity;
        int? kitchens = null;
        if (from != request.Kitchens)
        {
            var periodEndBefore = subscription.CurrentPeriodEnd;
            var snapshot = await gateway.SetQuantityAsync(subscription.ProviderSubscriptionId, request.Kitchens, cancellationToken);
            var to = Math.Max(1, snapshot.Quantity);
            subscription = await writes.SaveAcceptedAsync(
                subscription,
                async (row, ct) =>
                {
                    row.Quantity = to;
                    if (BusinessReads.PeriodUnpaid(row, snapshot))
                    {
                        // A renewal is unpaid: the period is held at the paid-through point (never moved on by a kitchen change).
                        await BusinessReads.ApplyProviderPeriodAsync(store, row, snapshot, ct);
                    }
                    else if (row.CurrentPeriodEnd == periodEndBefore) // else a webhook moved it after this snapshot was taken
                    {
                        row.CurrentPeriodEnd = snapshot.CurrentPeriodEnd ?? row.CurrentPeriodEnd;
                    }
                },
                sync.SyncAsync,
                cancellationToken);
            kitchens = BillingPlans.IsRunning(subscription.Status) ? to : null;
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.BusinessKitchensChanged,
                    "Organization",
                    organizationId.ToString(),
                    actor.Ip,
                    JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["subscriptionId"] = subscription.Id,
                        ["from"] = from,
                        ["to"] = to,
                    })),
                cancellationToken);
        }

        var dto = await BusinessReads.DtoAsync(
            organizations, store, plans, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken, gateway, subscription);
        return kitchens is null ? dto : dto with { Kitchens = kitchens };
    }
}

/// <summary>
/// Use case (SuperAdmin): cancel the organization's Business subscription at the period end (or the trial end). Access
/// stays until exactly then (<c>BusinessExpiresAt</c> loses the late-payment grace); idempotent. 409
/// <c>no-business-subscription</c>. Audited (<c>organizations.business-canceled</c>). A webhook at the same moment is never undone
/// (<see cref="SubscriptionWrites"/>); a subscription that is over by then stays as it is.
/// </summary>
public sealed class CancelBusinessSubscriptionHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IOrganizationStore organizations,
    SubscriptionWrites writes,
    OrganizationBillingSync sync,
    IAuditLogWriter audit,
    ICurrentUser caller,
    PlansOptions plans,
    TimeProvider timeProvider)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var actor = caller.RequireSuperAdmin();
        _ = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var subscription = await BusinessReads.RunningAsync(store, organizationId, cancellationToken);
        if (subscription?.ProviderSubscriptionId is null)
        {
            throw new StateConflictException(BillingProblemCodes.NoBusinessSubscription, "The organization has no running Business subscription.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (subscription.Status != SubscriptionStatus.CancelAtPeriodEnd)
        {
            var snapshot = await gateway.CancelAtPeriodEndAsync(subscription.ProviderSubscriptionId, cancellationToken);
            subscription = await writes.SaveAcceptedAsync(
                subscription,
                row => SubscriptionWrites.StopRenewal(row, snapshot, now),
                (row, ct) => row.ServiceStartedAt is null
                    ? Task.CompletedTask
                    : sync.SyncAsync(row, ct), // BusinessExpiresAt = exactly the period / trial end
                cancellationToken);
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.BusinessCanceled,
                    "Organization",
                    organizationId.ToString(),
                    actor.Ip,
                    JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["subscriptionId"] = subscription.Id,
                        ["endsAt"] = Utc.From(subscription.CurrentPeriodEnd),
                    })),
                cancellationToken);
        }

        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, now, cancellationToken, gateway, subscription);
    }
}

/// <summary>Use case (SuperAdmin): an organization's Business plan and subscription. 404 unknown organization.</summary>
public sealed class GetOrganizationBusinessHandler(
    IOrganizationStore organizations,
    IBillingStore store,
    ICurrentUser caller,
    PlansOptions plans,
    TimeProvider timeProvider,
    IPaymentGateway gateway)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        caller.RequireSuperAdmin();
        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken, gateway);
    }
}

// ---------------------------------------------------------------- The Owner + the link

/// <summary>
/// Use case (Owner): their organization's Business plan, kitchens, subscription status, trial end, current period
/// end and the next amount. The organization comes from the database, never from the client.
/// </summary>
public sealed class GetCompanyBusinessHandler(
    ICompanyDirectory directory,
    IOrganizationStore organizations,
    IBillingStore store,
    ICurrentUser caller,
    PlansOptions plans,
    TimeProvider timeProvider,
    IPaymentGateway gateway)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(CancellationToken cancellationToken)
    {
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        return await BusinessReads.DtoAsync(organizations, store, plans, actor.OrganizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken, gateway);
    }
}

/// <summary>
/// Use case: the Business checkout link (<c>GET /api/v1/billing/business-checkout?token=…</c>, anonymous: the signed token
/// names the organization, the Owner it was sent to, the kitchens and the period). When that person is not a live Owner any
/// more, the link works for the company's live Owner instead (the present holder of the subscription, else the
/// longest-serving): account, metadata, language and customer are theirs. Without a live Owner it is <c>invalid</c>. Creates a fresh hosted checkout: subscription
/// mode, the Business price of the organization's region × kitchens, the free trial unless the organization had a Business
/// trial, tax-id collection, card / SEPA Direct Debit, metadata <c>fridgefork_org</c>. The provider customer (the
/// organization) gets the organization's country (else the Owner's profile country) as its address country when it has none, so
/// the hosted page pre-selects it, the Owner's e-mail for receipts (<see cref="BusinessHolderSync"/>), and the organization's VAT number (<see cref="OrganizationVatNumbers"/>).
/// Failures go to the web app's company page with <c>business=&lt;reason&gt;</c>
/// (<see cref="BusinessCheckoutLinkResult.Failure"/>).
/// </summary>
public sealed class StartBusinessCheckoutHandler(
    IBusinessCheckoutTokens tokens,
    IOrganizationStore organizations,
    IBillingStore store,
    IPaymentGateway gateway,
    OrganizationVatNumbers vatNumbers,
    BusinessHolderSync holders,
    IUserAccounts accounts,
    IUserProfiles profiles,
    BillingOptions options,
    PlansOptions plans,
    AppOptions app)
{
    public async Task<BusinessCheckoutLinkResult> HandleAsync(string? token, Language requestLanguage, CancellationToken cancellationToken)
    {
        var baseUrl = app.NormalizedBaseUrl()
            ?? throw new InvalidOperationException("App:PublicWebBaseUrl is required for the Business checkout link.");
        BusinessCheckoutLinkResult Fail(string reason, Language language) =>
            new(new Uri($"{baseUrl}/{language.ToCode()}/company?business={reason}"), reason);

        if (tokens.Validate(token) is not { } claims
            || claims.Kitchens is < BusinessLimits.MinKitchens or > BusinessLimits.MaxKitchens)
        {
            return Fail("invalid", requestLanguage);
        }

        var detail = await organizations.GetAsync(claims.OrganizationId, cancellationToken);
        var history = await store.ListOrganizationSubscriptionsAsync(claims.OrganizationId, cancellationToken);
        var ownerId = detail is null ? null : await holders.ChooseAsync(detail, history, wanted: claims.CompanyAdminId, cancellationToken);
        var account = await accounts.FindByIdAsync(ownerId ?? claims.CompanyAdminId, cancellationToken);
        var language = account?.PreferredLanguage ?? requestLanguage;
        if (detail is null || ownerId is null || account is null)
        {
            return Fail("invalid", language);
        }

        if (!options.CheckoutEnabled || !detail.IsActive)
        {
            return Fail("unavailable", language);
        }

        var running = history.Where(s => BillingPlans.IsRunning(s.Status) && s.Status != SubscriptionStatus.PendingStart).ToList();
        if (running.Count > 0)
        {
            return Fail(BusinessReads.AllEnding(running) ? "subscription-ending" : "already-subscribed", language);
        }

        var region = plans.RegionForCountry(detail.CountryCode);
        var trialDays = plans.TrialDays > 0 && !history.Any(s => s.TrialEndsAt is not null) ? plans.TrialDays : 0;

        // The company's billing country: the organization's, else the Owner's profile country. It becomes the
        // provider customer's address country (when it has none), so the hosted page pre-selects it.
        var country = BillingCountry.Normalize(detail.CountryCode)
            ?? BillingCountry.Normalize((await profiles.GetAsync(account.Id, cancellationToken))?.CountryCode);

        // The organization's own customer (never the Owner's personal one), so a second checkout does not make a second
        // customer. An existing one may still carry the e-mail of an earlier Owner. With the company's VAT number, when
        // FridgeFork has it, the provider does not ask for it on its page.
        var customer = new BillingCustomer(account.Id, account.Email, detail.Name, language, claims.OrganizationId, country);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            customer, BusinessReads.CustomerIdOf(history, gateway.Provider), cancellationToken);
        await holders.TellProviderAsync(customerId, customer, cancellationToken);
        await vatNumbers.ApplyAtCheckoutAsync(claims.OrganizationId, customerId, detail.VatNumber, cancellationToken);
        var attempt = Guid.CreateVersion7();
        var lang = language.ToCode();
        var session = await gateway.CreateCheckoutAsync(
            new CheckoutRequest(
                customerId,
                BillingTier.Business,
                claims.Period,
                PaymentMethodGroup.AutoRenew,
                new CheckoutMetadata(account.Id, attempt, BillingTier.Business, claims.Period, StartImmediately: true, region, claims.OrganizationId),
                trialDays > 0 ? trialDays : null,
                language,
                country ?? "FI",
                $"{baseUrl}/{lang}/company?business=started&session_id={{CHECKOUT_SESSION_ID}}",
                $"{baseUrl}/{lang}/company?business=canceled",
                "business-" + attempt.ToString("N"),
                region,
                claims.Kitchens),
            cancellationToken);
        return new BusinessCheckoutLinkResult(session.Url, null);
    }
}
