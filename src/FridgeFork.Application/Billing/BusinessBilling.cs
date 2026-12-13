using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Persistence;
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
/// <param name="Kitchens">1–500. Prorated at once: the difference is added to the next invoice.</param>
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
/// <param name="UnitGross">The list price of one kitchen per period.</param>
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
    decimal UnitGross,
    string Currency,
    int TrialDays,
    string CheckoutUrl,
    DateTimeOffset ExpiresAt,
    bool EmailSent);

/// <summary>An organization's Business plan and subscription (<c>GET /company/business</c>, <c>/admin/organizations/{id}/business</c>).</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="Plan"><c>none</c> or <c>business</c>.</param>
/// <param name="Kitchens">Paid kitchens, or null.</param>
/// <param name="BusinessExpiresAt">When the Business access ends (UTC; trial or period end + grace), or null.</param>
/// <param name="Active">True while the Business access runs (<paramref name="BusinessExpiresAt"/> in the future).</param>
/// <param name="SubscriptionId">The current (else the newest) Business subscription, or null when there never was one.</param>
/// <param name="Status">Its status (<c>trialing</c>, <c>active</c>, <c>cancelAtPeriodEnd</c>, <c>ended</c>, …), or null.</param>
/// <param name="Period"><c>monthly</c> or <c>yearly</c>, or null.</param>
/// <param name="TrialEndsAt">When its free trial ends (UTC), or null.</param>
/// <param name="CurrentPeriodEnd">The end of the current period (UTC), or null.</param>
/// <param name="NextAmount">
/// The next charge incl. VAT (list price per kitchen × kitchens) when it renews, else null. Reverse-charge B2B invoices may
/// differ (Stripe computes the tax from the company's address and VAT id).
/// </param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="CancelAtPeriodEnd">True when it ends at <paramref name="CurrentPeriodEnd"/> without renewing.</param>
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
    bool CancelAtPeriodEnd);

/// <summary>Where <c>GET /billing/business-checkout</c> sends the browser.</summary>
/// <param name="Location">The provider's checkout page, or the web app's company page explaining what went wrong.</param>
/// <param name="Failure">Null on success; else <c>invalid</c>, <c>unavailable</c> or <c>already-subscribed</c>.</param>
public sealed record BusinessCheckoutLinkResult(Uri Location, string? Failure);

// ---------------------------------------------------------------- Sync (webhook side)

/// <summary>
/// Copies a Business subscription's state onto its organization (the subscription is the source of truth):
/// <c>Plan</c> = Business, <c>BusinessKitchens</c> = quantity, <c>BusinessExpiresAt</c> = trial or period end +
/// <c>Billing:AccessGraceDays</c>, and the buying company admin's <c>CompanyUserLimit</c> = kitchens. An ended subscription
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
            var end = subscription.CurrentPeriodEnd ?? subscription.TrialEndsAt;
            expires = end is { } e ? options.AutoRenewAccessUntil(e) : detail.BusinessExpiresAt;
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

    /// <summary>The organization's Business plan with its current (else newest) subscription.</summary>
    public static async Task<BusinessSubscriptionDto> DtoAsync(
        IOrganizationStore organizations,
        IBillingStore store,
        PlansOptions plans,
        Guid organizationId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var detail = await organizations.GetAsync(organizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", organizationId.ToString());
        var all = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        var current = all.Where(s => BillingPlans.IsRunning(s.Status)).OrderByDescending(s => s.ContractConcludedAt).FirstOrDefault()
            ?? all.OrderByDescending(s => s.ContractConcludedAt).FirstOrDefault();
        var renews = current is { Status: SubscriptionStatus.Active or SubscriptionStatus.Trialing or SubscriptionStatus.PendingStart };
        return new BusinessSubscriptionDto(
            organizationId,
            detail.Plan,
            detail.BusinessKitchens,
            Utc.From(detail.BusinessExpiresAt),
            BusinessAccess.IsActive(detail.Plan, detail.IsActive, Utc.From(detail.BusinessExpiresAt), new DateTimeOffset(nowUtc, TimeSpan.Zero)),
            current?.Id,
            current?.Status,
            current?.Period,
            Utc.From(current?.TrialEndsAt),
            Utc.From(current?.CurrentPeriodEnd),
            renews ? plans.PricesFor(current!.Region).For(BillingTier.Business, current.Period) * Math.Max(1, current.Quantity) : null,
            plans.Currency,
            current?.Status == SubscriptionStatus.CancelAtPeriodEnd);
    }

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
/// prorates at once; the organization and the company admin's user limit follow. 409 <c>no-business-subscription</c>.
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
            subscription.CurrentPeriodEnd = snapshot.CurrentPeriodEnd ?? subscription.CurrentPeriodEnd;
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

        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

/// <summary>
/// Use case (SuperAdmin): cancel the organization's Business subscription at the period end (or the trial end). Access
/// stays until then; idempotent. 409 <c>no-business-subscription</c>. Audited (<c>organizations.business-canceled</c>).
/// </summary>
public sealed class CancelBusinessSubscriptionHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IOrganizationStore organizations,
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

        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, now, cancellationToken);
    }
}

/// <summary>Use case (SuperAdmin): an organization's Business plan and subscription. 404 unknown organization.</summary>
public sealed class GetOrganizationBusinessHandler(
    IOrganizationStore organizations,
    IBillingStore store,
    ICurrentUser caller,
    PlansOptions plans,
    TimeProvider timeProvider)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        caller.RequireSuperAdmin();
        return await BusinessReads.DtoAsync(organizations, store, plans, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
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
    TimeProvider timeProvider)
{
    public async Task<BusinessSubscriptionDto> HandleAsync(CancellationToken cancellationToken)
    {
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        return await BusinessReads.DtoAsync(organizations, store, plans, actor.OrganizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

/// <summary>
/// Use case: the Business checkout link (<c>GET /api/v1/billing/business-checkout?token=…</c>, anonymous: the signed token
/// names the organization, the company admin, the kitchens and the period). Creates a fresh hosted checkout: subscription
/// mode, the Business price of the organization's region × kitchens, the free trial unless the organization had a Business
/// trial, tax-id collection, card / SEPA Direct Debit, metadata <c>fridgefork_org</c>. Failures go to the web app's company
/// page with <c>business=&lt;reason&gt;</c>.
/// </summary>
public sealed class StartBusinessCheckoutHandler(
    IBusinessCheckoutTokens tokens,
    IOrganizationStore organizations,
    IBillingStore store,
    IPaymentGateway gateway,
    IUserAccounts accounts,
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
        var knownCustomer = history.Select(s => s.ProviderCustomerId).FirstOrDefault(c => c is not null);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            new BillingCustomer(claims.CompanyAdminId, account.Email, detail.Name, language, claims.OrganizationId), knownCustomer, cancellationToken);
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
                string.IsNullOrWhiteSpace(detail.CountryCode) ? "FI" : detail.CountryCode.ToUpperInvariant(),
                $"{baseUrl}/{lang}/company?business=started&session_id={{CHECKOUT_SESSION_ID}}",
                $"{baseUrl}/{lang}/company?business=canceled",
                "business-" + attempt.ToString("N"),
                region,
                claims.Kitchens),
            cancellationToken);
        return new BusinessCheckoutLinkResult(session.Url, null);
    }
}
