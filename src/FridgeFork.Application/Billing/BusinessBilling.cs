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
/// Which company admin of the organization gets the link (and buys); null = the first live one by e-mail.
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
/// <param name="CompanyAdminUserId">The company admin the link was sent to.</param>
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
/// <param name="Status">Its status (<c>trialing</c>, <c>active</c>, <c>cancelAtPeriodEnd</c>, <c>ended</c>, …), or null.</param>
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
/// <param name="CancelAtPeriodEnd">True when it ends at <paramref name="CurrentPeriodEnd"/> without renewing.</param>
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
    string? PayInvoiceUrl = null);

/// <summary>Where <c>GET /billing/business-checkout</c> sends the browser.</summary>
/// <param name="Location">The provider's checkout page, or the web app's company page explaining what went wrong.</param>
/// <param name="Failure">Null on success; else <c>invalid</c>, <c>unavailable</c> or <c>already-subscribed</c>.</param>
public sealed record BusinessCheckoutLinkResult(Uri Location, string? Failure);

// ---------------------------------------------------------------- Sync (webhook side)

/// <summary>
/// Copies a Business subscription's state onto its organization (the subscription is the source of truth):
/// <c>Plan</c> = Business, <c>BusinessKitchens</c> = quantity, <c>BusinessExpiresAt</c> = trial or period end +
/// <c>Billing:AccessGraceDays</c> while it renews (exactly the trial or period end once cancelled; never later than the
/// stored value while a failed payment is open), and the buying company admin's <c>CompanyUserLimit</c> = kitchens. An ended subscription
/// keeps the plan and lets the access lapse (the expiry is never extended, and is cut to now); an incomplete one (no
/// payment yet, no trial) changes nothing. Organization rows never go through <see cref="SubscriptionAccess"/>: no personal
/// role is granted or revoked. Audited (<c>organizations.business-plan-synced</c>) when something changed.
/// </summary>
public sealed partial class OrganizationBillingSync(
    IOrganizationStore organizations,
    ICompanyAdminRoles companyAdmins,
    IAuditLogWriter audit,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<OrganizationBillingSync> logger)
{
    public async Task SyncAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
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

        var changed = detail.Plan != OrganizationPlan.Business || detail.BusinessKitchens != kitchens || detail.BusinessExpiresAt != expires;
        if (changed)
        {
            _ = await organizations.SetBusinessPlanAsync(
                new OrganizationBusinessUpdate(organizationId, OrganizationPlan.Business, kitchens, expires, now), cancellationToken);
        }

        int? limitBefore = null;
        if (!ended)
        {
            limitBefore = await companyAdmins.SetCompanyUserLimitAsync(subscription.UserId, Math.Min(kitchens, CompanyUserLimits.Max), cancellationToken);
        }

        if (changed || (limitBefore is { } before && before != kitchens))
        {
            await audit.WriteAsync(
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
                        ["kitchens"] = kitchens,
                        ["businessExpiresAt"] = Utc.From(expires),
                        ["companyAdminId"] = subscription.UserId,
                        ["userLimitFrom"] = limitBefore,
                        ["userLimitTo"] = ended ? limitBefore : kitchens,
                    })),
                cancellationToken);
        }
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
    /// </summary>
    public static async Task<BusinessSubscriptionDto> DtoAsync(
        IOrganizationStore organizations,
        IBillingStore store,
        PlansOptions plans,
        Guid organizationId,
        DateTime nowUtc,
        CancellationToken cancellationToken,
        IPaymentGateway? gateway = null)
    {
        var detail = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var all = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        var current = all.Where(s => BillingPlans.IsRunning(s.Status)).OrderByDescending(s => s.ContractConcludedAt).FirstOrDefault()
            ?? all.OrderByDescending(s => s.ContractConcludedAt).FirstOrDefault();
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
            current?.Status,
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
            payInvoiceUrl);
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
    /// The free trial still runs: trialing (or cancelled during the trial), the trial end ahead, and the current period not
    /// past it (a trial ended early is followed by a paid period that ends later).
    /// </summary>
    private static bool InTrial(Subscription subscription, DateTime nowUtc) =>
        subscription is { Status: SubscriptionStatus.Trialing or SubscriptionStatus.CancelAtPeriodEnd, TrialEndsAt: { } trialEnd }
        && trialEnd > nowUtc
        && (subscription.CurrentPeriodEnd is null || subscription.CurrentPeriodEnd <= trialEnd);

    /// <summary>The e-mail language of a company admin: their own, else the organization's country language, else English.</summary>
    public static Language LanguageFor(UserAccount? account, string? countryCode) =>
        account?.PreferredLanguage
        ?? (string.Equals(countryCode, "BG", StringComparison.OrdinalIgnoreCase) ? Language.Bg
            : string.Equals(countryCode, "FI", StringComparison.OrdinalIgnoreCase) ? Language.Fi
            : Language.En);
}

// ---------------------------------------------------------------- Admin handlers

/// <summary>
/// Use case (SuperAdmin): e-mail an organization's company admin a signed Business checkout link
/// (<c>GET /billing/business-checkout?token=…</c>, valid <c>Billing:BusinessCheckoutLinkDays</c> = 14 days) for
/// <c>kitchens</c> × the per-kitchen price of the organization's region and <c>period</c>, with the free trial when the
/// organization never had a Business trial, and the onboarding-fee note (invoiced separately, never part of checkout).
/// 404 unknown organization; 409 <c>organization-inactive</c>, <c>no-company-admin</c>, <c>business-subscription-exists</c>;
/// 403 <c>feature-disabled</c> while <c>Billing:CheckoutEnabled</c> is off. Audited (<c>organizations.business-checkout-sent</c>).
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
    /// <summary>The Business checkout link's path under the web origin (the web app proxies <c>/api</c> to the API).</summary>
    public const string LinkPath = "/api/v1/billing/business-checkout";

    public async Task<BusinessCheckoutLinkDto> HandleAsync(Guid organizationId, BusinessCheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        CheckoutGuards.RequireEnabled(options);
        var baseUrl = app.NormalizedBaseUrl()
            ?? throw new InvalidOperationException("App:PublicWebBaseUrl is required for the Business checkout link.");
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
            ?? throw new StateConflictException(BillingProblemCodes.NoCompanyAdmin, "The organization has no live company admin to send the link to.");
        var account = await accounts.FindByIdAsync(admin.UserId, cancellationToken)
            ?? throw new StateConflictException(BillingProblemCodes.NoCompanyAdmin, "The company admin account is gone.");

        var history = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        if (history.Any(s => BillingPlans.IsRunning(s.Status)))
        {
            throw new StateConflictException(BillingProblemCodes.BusinessSubscriptionExists, "The organization already has a running Business subscription.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var region = plans.RegionForCountry(detail.CountryCode);
        var trialDays = plans.TrialDays > 0 && !history.Any(s => s.TrialEndsAt is not null) ? plans.TrialDays : 0;
        var expires = now.AddDays(Math.Clamp(options.BusinessCheckoutLinkDays, 1, 60));
        var token = tokens.Issue(new BusinessCheckoutClaims(organizationId, admin.UserId, request.Kitchens, request.Period), expires);
        var url = $"{baseUrl}{LinkPath}?token={Uri.EscapeDataString(token)}";
        var unit = plans.PricesFor(region).For(BillingTier.Business, request.Period);
        var language = BusinessReads.LanguageFor(account, detail.CountryCode);

        var sent = true;
        try
        {
            await email.SendAsync(
                BusinessCheckoutEmail.Create(
                    account.Email,
                    language,
                    new BusinessOffer(detail.Name, request.Kitchens, request.Period, unit, plans.Currency, trialDays, url, expires, options.Withdrawal.ResolveTimeZone())),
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
/// the failed-payment flow), fewer become a credit on the next invoice. The organization and the company admin's user limit
/// follow. 409 <c>no-business-subscription</c>.
/// Audited (<c>organizations.business-kitchens-changed</c>, <c>from</c> and <c>to</c>).
/// </summary>
public sealed class SetBusinessKitchensHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IOrganizationStore organizations,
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
        if (from != request.Kitchens)
        {
            var snapshot = await gateway.SetQuantityAsync(subscription.ProviderSubscriptionId, request.Kitchens, cancellationToken);
            subscription.Quantity = Math.Max(1, snapshot.Quantity);
            if (BusinessReads.PeriodUnpaid(subscription, snapshot))
            {
                // A renewal is unpaid: the period is held at the paid-through point (never moved on by a kitchen change).
                await BusinessReads.ApplyProviderPeriodAsync(store, subscription, snapshot, cancellationToken);
            }
            else
            {
                subscription.CurrentPeriodEnd = snapshot.CurrentPeriodEnd ?? subscription.CurrentPeriodEnd;
            }

            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
            await sync.SyncAsync(subscription, cancellationToken);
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
                        ["to"] = subscription.Quantity,
                    })),
                cancellationToken);
        }

        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken, gateway);
    }
}

/// <summary>
/// Use case (SuperAdmin): cancel the organization's Business subscription at the period end (or the trial end). Access
/// stays until exactly then (<c>BusinessExpiresAt</c> loses the late-payment grace); idempotent. 409
/// <c>no-business-subscription</c>. Audited (<c>organizations.business-canceled</c>).
/// </summary>
public sealed class CancelBusinessSubscriptionHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IOrganizationStore organizations,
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
            subscription.Status = SubscriptionStatus.CancelAtPeriodEnd;
            subscription.CanceledAt = now;
            subscription.CurrentPeriodEnd ??= snapshot.CurrentPeriodEnd;
            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
            if (subscription.ServiceStartedAt is not null)
            {
                await sync.SyncAsync(subscription, cancellationToken); // BusinessExpiresAt = exactly the period / trial end
            }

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

        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, now, cancellationToken, gateway);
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

// ---------------------------------------------------------------- Company admin + the link

/// <summary>
/// Use case (company admin): their organization's Business plan, kitchens, subscription status, trial end, current period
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
/// names the organization, the company admin, the kitchens and the period). Creates a fresh hosted checkout: subscription
/// mode, the Business price of the organization's region × kitchens, the free trial unless the organization had a Business
/// trial, tax-id collection, card / SEPA Direct Debit, metadata <c>fridgefork_org</c>. The provider customer (the
/// organization) gets the organization's country (else the company admin's profile country) as its address country when it
/// has none, so the hosted page pre-selects it. Failures go to the web app's company page with <c>business=&lt;reason&gt;</c>.
/// </summary>
public sealed class StartBusinessCheckoutHandler(
    IBusinessCheckoutTokens tokens,
    IOrganizationStore organizations,
    IBillingStore store,
    IPaymentGateway gateway,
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
        var account = await accounts.FindByIdAsync(claims.CompanyAdminId, cancellationToken);
        var language = account?.PreferredLanguage ?? requestLanguage;
        if (detail is null || account is null || !detail.CompanyAdmins.Any(a => a.UserId == claims.CompanyAdminId && !a.IsDeleted))
        {
            return Fail("invalid", language);
        }

        if (!options.CheckoutEnabled || !detail.IsActive)
        {
            return Fail("unavailable", language);
        }

        var history = await store.ListOrganizationSubscriptionsAsync(claims.OrganizationId, cancellationToken);
        if (history.Any(s => BillingPlans.IsRunning(s.Status) && s.Status != SubscriptionStatus.PendingStart))
        {
            return Fail("already-subscribed", language);
        }

        var region = plans.RegionForCountry(detail.CountryCode);
        var trialDays = plans.TrialDays > 0 && !history.Any(s => s.TrialEndsAt is not null) ? plans.TrialDays : 0;

        // The company's billing country: the organization's, else the company admin's profile country. It becomes the
        // provider customer's address country (when it has none), so the hosted page pre-selects it.
        var country = BillingCountry.Normalize(detail.CountryCode)
            ?? BillingCountry.Normalize((await profiles.GetAsync(claims.CompanyAdminId, cancellationToken))?.CountryCode);
        var knownCustomer = history.Select(s => s.ProviderCustomerId).FirstOrDefault(c => c is not null);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            new BillingCustomer(claims.CompanyAdminId, account.Email, detail.Name, language, claims.OrganizationId, country), knownCustomer, cancellationToken);
        var attempt = Guid.CreateVersion7();
        var lang = language.ToCode();
        var session = await gateway.CreateCheckoutAsync(
            new CheckoutRequest(
                customerId,
                BillingTier.Business,
                claims.Period,
                PaymentMethodGroup.AutoRenew,
                new CheckoutMetadata(claims.CompanyAdminId, attempt, BillingTier.Business, claims.Period, StartImmediately: true, region, claims.OrganizationId),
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
