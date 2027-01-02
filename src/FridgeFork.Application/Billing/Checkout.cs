using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>A price question for the checkout page (<c>POST /api/v1/me/billing/checkout-quote</c>).</summary>
/// <param name="Plan"><c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>.</param>
/// <param name="MethodGroup"><c>autoRenew</c> (card, Klarna, SEPA) or <c>prepaid</c> (MobilePay, bank transfer; yearly only).</param>
/// <param name="Country">
/// The billing country, ISO 3166-1 alpha-2 (e.g. <c>FI</c>): only previews the VAT included in the price. The price is the
/// account's region price (<c>priceRegion</c> on <c>GET /me</c>), whatever the country; at checkout Stripe charges the VAT
/// of the address the customer enters.
/// </param>
public sealed record CheckoutQuoteRequest(PlanChoice Plan, PaymentMethodGroup MethodGroup, string Country);

/// <summary>Starts a checkout (<c>POST /api/v1/me/billing/checkout</c>). Every purchase starts at once (with the free trial when eligible).</summary>
/// <param name="Plan"><c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>.</param>
/// <param name="MethodGroup"><c>autoRenew</c> or <c>prepaid</c> (yearly only).</param>
/// <param name="Country">The billing country, ISO 3166-1 alpha-2 (VAT preview only; Stripe collects the real address).</param>
/// <param name="WordingVersion">The <c>wordingVersion</c> of the quote whose <c>startNowText</c> was shown.</param>
public sealed record StartCheckoutRequest(PlanChoice Plan, PaymentMethodGroup MethodGroup, string Country, string WordingVersion);

/// <summary>A checkout request with the request data the endpoint adds (never from the body).</summary>
/// <param name="Request">The body.</param>
/// <param name="Language">The request language (the checkout page, e-mails and the consent text).</param>
/// <param name="UserAgent">The <c>User-Agent</c> header (stored with the consent as evidence), or null.</param>
public sealed record StartCheckoutCommand(StartCheckoutRequest Request, Language Language, string? UserAgent);

/// <summary>The price and the terms the checkout page shows.</summary>
/// <param name="Plan">The plan asked for.</param>
/// <param name="MethodGroup">The payment-method group asked for.</param>
/// <param name="Methods">The payment methods of the group (<c>card</c>, <c>klarna</c>, <c>sepaDebit</c> / <c>mobilePay</c>, <c>bankTransfer</c>).</param>
/// <param name="Country">The billing country (upper case).</param>
/// <param name="Currency">ISO 4217, e.g. <c>EUR</c>.</param>
/// <param name="AmountNet">The part of the price without VAT, per period (gross − VAT).</param>
/// <param name="Vat">The VAT included in the price for <paramref name="Country"/>.</param>
/// <param name="VatRatePercent">VAT rate, e.g. 25.5.</param>
/// <param name="AmountGross">
/// The total charged per period, VAT included: always the account's region price from <c>GET /plans</c>, whatever the
/// country. Show this as the price.
/// </param>
/// <param name="Period"><c>month</c> or <c>year</c>.</param>
/// <param name="RenewsAutomatically">True for <c>autoRenew</c>; prepaid years do not renew (a reminder e-mail comes before the end).</param>
/// <param name="CompensationMayApply">
/// True when withdrawing after the start may cost a proportionate amount (shown in <paramref name="StartNowText"/>). Always
/// false since the "start now" box was removed: every withdrawal refunds in full.
/// </param>
/// <param name="WordingVersion">Send this back in <c>POST /me/billing/checkout</c>.</param>
/// <param name="StartNowText">
/// The information text shown next to Pay (the subscription starts at once, the withdrawal right), in the request language,
/// plain text: show it exactly (the consent stores a hash of it). There is no checkbox.
/// </param>
/// <param name="WithdrawalDeadline">When the withdrawal period would end for a purchase made now (UTC).</param>
/// <param name="TrialDays">
/// The free trial this purchase gets, in days: <c>Plans:TrialDays</c> (7) when the account never had a trial, else 0.
/// </param>
/// <param name="TrialEndsAt">
/// When the free trial of a purchase made now would end (UTC), or null without a trial. Auto-renew: the first charge of
/// <paramref name="AmountGross"/> happens then unless cancelled before ("Free until {date}, then {price}"). Prepaid: no
/// payment page now; the contract confirmation e-mail, sent at once, has the link to pay for the year any time before this
/// date. The paid year starts when the trial ends.
/// </param>
public sealed record CheckoutQuoteResponse(
    PlanChoice Plan,
    PaymentMethodGroup MethodGroup,
    IReadOnlyList<PaymentMethodType> Methods,
    string Country,
    string Currency,
    decimal AmountNet,
    decimal Vat,
    decimal VatRatePercent,
    decimal AmountGross,
    string Period,
    bool RenewsAutomatically,
    bool CompensationMayApply,
    string WordingVersion,
    string StartNowText,
    DateTimeOffset WithdrawalDeadline,
    int TrialDays,
    DateTimeOffset? TrialEndsAt);

/// <summary>A started checkout: send the browser to <paramref name="RedirectUrl"/>.</summary>
/// <param name="CheckoutId">The provider's session id (the return page gets it as <c>session_id</c>); for a prepaid trial, FridgeFork's own reference.</param>
/// <param name="RedirectUrl">
/// The hosted payment page; for a prepaid trial (nothing to pay now) the web app's checkout return page.
/// </param>
/// <param name="ExpiresAt">When the payment page stops working (UTC); for a prepaid trial, now.</param>
/// <param name="TrialEndsAt">
/// Set when a prepaid free trial already started (access is granted at once; refresh the token): when it ends unless the
/// year is paid. Null otherwise (an auto-renewing trial starts when the provider confirms the checkout).
/// </param>
public sealed record StartCheckoutResponse(string CheckoutId, string RedirectUrl, DateTimeOffset ExpiresAt, DateTimeOffset? TrialEndsAt = null);

/// <summary>Shared input rules of the quote and the checkout.</summary>
internal static partial class CheckoutInputRules
{
    [GeneratedRegex("^[A-Za-z]{2}$", RegexOptions.CultureInvariant)]
    public static partial Regex CountryPattern();

    public static bool IsPaidPlan(PlanChoice plan) => BillingPlans.Of(plan) is not null;

    public static bool PrepaidAllowed(PlanChoice plan, PaymentMethodGroup group) =>
        group != PaymentMethodGroup.Prepaid || BillingPlans.Of(plan) is { Period: BillingPeriod.Yearly };
}

/// <summary>Rules for <see cref="CheckoutQuoteRequest"/>.</summary>
public sealed class CheckoutQuoteRequestValidator : AbstractValidator<CheckoutQuoteRequest>
{
    public CheckoutQuoteRequestValidator()
    {
        RuleFor(r => r.Plan).IsInEnum().Must(CheckoutInputRules.IsPaidPlan).WithMessage("'plan' must be a paid plan.");
        RuleFor(r => r.MethodGroup).IsInEnum();
        RuleFor(r => r).Must(r => CheckoutInputRules.PrepaidAllowed(r.Plan, r.MethodGroup))
            .WithName("methodGroup").OverridePropertyName("methodGroup")
            .WithErrorCode(BillingProblemCodes.PrepaidYearlyOnly)
            .WithMessage("'methodGroup' prepaid is for yearly plans only.");
        RuleFor(r => r.Country).NotEmpty().Must(c => c is not null && CheckoutInputRules.CountryPattern().IsMatch(c))
            .WithMessage("'country' must be a two-letter country code.");
    }
}

/// <summary>Rules for <see cref="StartCheckoutRequest"/>.</summary>
public sealed class StartCheckoutRequestValidator : AbstractValidator<StartCheckoutRequest>
{
    public StartCheckoutRequestValidator()
    {
        RuleFor(r => r.Plan).IsInEnum().Must(CheckoutInputRules.IsPaidPlan).WithMessage("'plan' must be a paid plan.");
        RuleFor(r => r.MethodGroup).IsInEnum();
        RuleFor(r => r).Must(r => CheckoutInputRules.PrepaidAllowed(r.Plan, r.MethodGroup))
            .WithName("methodGroup").OverridePropertyName("methodGroup")
            .WithErrorCode(BillingProblemCodes.PrepaidYearlyOnly)
            .WithMessage("'methodGroup' prepaid is for yearly plans only.");
        RuleFor(r => r.Country).NotEmpty().Must(c => c is not null && CheckoutInputRules.CountryPattern().IsMatch(c))
            .WithMessage("'country' must be a two-letter country code.");
        RuleFor(r => r.WordingVersion).NotEmpty().MaximumLength(20);
    }
}

/// <summary>
/// Use case: the price with VAT and the terms of a plan for the checkout page. Signed-in consumers only (company members,
/// company admins and Admin+ get 403), only while <c>Billing:CheckoutEnabled</c> (else 403 <c>feature-disabled</c>), and
/// not while a subscription runs (409 <c>subscription-exists</c>). Makes one provider call (the tax calculation). Tells
/// whether the purchase gets the free trial (one per account).
/// </summary>
public sealed class GetCheckoutQuoteHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionWrites writes,
    IUserAccounts accounts,
    ICurrentUser caller,
    BillingOptions options,
    PlansOptions plans,
    TimeProvider timeProvider)
{
    public async Task<CheckoutQuoteResponse> HandleAsync(CheckoutQuoteRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        CheckoutGuards.RequireEnabled(options);
        var account = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        CheckoutEligibility.Require(account);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (tier, period) = BillingPlans.Of(request.Plan) ?? throw new ValidationException([new ValidationFailure("plan", "'plan' must be a paid plan.")]);
        if (await CheckoutGuards.FindHalfStartedTrialAsync(store, account, request.MethodGroup, tier, now, cancellationToken) is null)
        {
            await CheckoutGuards.RequireNoRunningSubscriptionAsync(store, writes, userId, now, cancellationToken);
        }

        var country = request.Country.ToUpperInvariant();
        var quote = await gateway.QuoteAsync(new QuoteRequest(tier, period, request.MethodGroup, country, account.PriceRegion), cancellationToken);
        var trialDays = BillingPlans.TrialEligible(account, plans) ? plans.TrialDays : 0;
        return CheckoutGuards.Response(request.Plan, request.MethodGroup, country, period, quote, options.Withdrawal, language, now, trialDays);
    }
}

/// <summary>
/// Use case: starts a checkout and stores the "start now" consent first (append-only evidence).
/// <list type="number">
/// <item>Same gates as <see cref="GetCheckoutQuoteHandler"/>; the prepaid group on a monthly plan is 400; an outdated
/// <c>wordingVersion</c> is 400 <c>consent-wording-outdated</c>.</item>
/// <item>Every purchase starts at once (the deferred start was removed, D7). The consent row keeps the evidence:
/// <c>Ticked</c> = <c>InitiallyTicked</c> = true, the wording version and the SHA-256 of the exact text, the quoted total,
/// language, IP and user agent. The withdrawal rules engine is unchanged, so a withdrawal always refunds in full.</item>
/// <item><b>Auto-renew</b>: a hosted Checkout session; with the free trial (<c>Plans:TrialDays</c>) when the account never
/// had one (<c>TrialUsedAt</c> null). Access starts from the verified webhook (trialing or paid), never here. The provider
/// customer's address country is the profile country (else the request's billing country) when it has none yet, so the
/// hosted page pre-selects it.</item>
/// <item><b>Prepaid</b>, trial-eligible (D5): no payment page. A <see cref="SubscriptionStatus.Trialing"/> prepaid row is
/// stored, access is granted until the trial end, <c>TrialUsedAt</c> is set and the contract confirmation is e-mailed, with the
/// link to pay for the year at once; the billing job sends reminders while it is unpaid. Not eligible: today's direct prepaid checkout. No provider event repeats
/// this start, so the same request does: when an earlier one stopped half way, it finishes the trial that is there and gets
/// the same answer. The prepaid requests of one account run one after another (an application lock).</item>
/// </list>
/// </summary>
public sealed class StartCheckoutHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    SubscriptionWrites writes,
    IUserAccounts accounts,
    IUserProfiles profiles,
    IUserAdministration users,
    SubscriptionAccess access,
    BillingAudit audit,
    ICurrentUser caller,
    BillingOptions options,
    PlansOptions plans,
    AppOptions app,
    TimeProvider timeProvider)
{
    /// <summary>How long a prepaid request waits for an earlier one of the same account.</summary>
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(20);

    public async Task<StartCheckoutResponse> HandleAsync(StartCheckoutCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        var userId = caller.RequireSignedIn();
        CheckoutGuards.RequireEnabled(options);
        if (!string.Equals(request.WordingVersion, ConsentWording.CurrentVersion, StringComparison.Ordinal))
        {
            throw new ValidationException(
            [
                new ValidationFailure("wordingVersion", "'wordingVersion' is not the current consent wording: reload the quote.")
                {
                    ErrorCode = BillingProblemCodes.ConsentWordingOutdated,
                },
            ]);
        }

        // A prepaid trial starts right here, without the provider: two requests at once must not start two of them.
        return request.MethodGroup == PaymentMethodGroup.Prepaid
            ? await store.RunExclusiveAsync($"checkout-prepaid:{userId:N}", LockTimeout, ct => StartAsync(command, userId, ct), cancellationToken)
            : await StartAsync(command, userId, cancellationToken);
    }

    private async Task<StartCheckoutResponse> StartAsync(StartCheckoutCommand command, Guid userId, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var account = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        CheckoutEligibility.Require(account);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (tier, period) = BillingPlans.Of(request.Plan) ?? throw new ValidationException([new ValidationFailure("plan", "'plan' must be a paid plan.")]);
        var halfStarted = await CheckoutGuards.FindHalfStartedTrialAsync(store, account, request.MethodGroup, tier, now, cancellationToken);
        if (halfStarted is null)
        {
            await CheckoutGuards.RequireNoRunningSubscriptionAsync(store, writes, userId, now, cancellationToken);
        }

        var baseUrl = app.NormalizedBaseUrl()
            ?? throw new InvalidOperationException("App:PublicWebBaseUrl is required for the checkout return links.");
        var country = request.Country.ToUpperInvariant();
        var trialDays = BillingPlans.TrialEligible(account, plans) ? plans.TrialDays : 0;

        var quote = await gateway.QuoteAsync(new QuoteRequest(tier, period, request.MethodGroup, country, account.PriceRegion), cancellationToken);
        var text = ConsentWording.Text(command.Language, compensationMayApply: false);
        var consentId = Guid.CreateVersion7();
        var consent = new ImmediateStartConsent
        {
            Id = consentId,
            UserId = userId,
            Ticked = true,
            InitiallyTicked = true, // no box any more: never an express request, so a withdrawal always refunds in full
            ConsentedAt = now,
            WordingVersion = ConsentWording.CurrentVersion,
            WordingTextHash = ConsentWording.Hash(text),
            Language = command.Language,
            Tier = tier,
            Period = period,
            QuotedGross = quote.AmountGross,
            Currency = quote.Currency,
            Ip = Truncate(caller.IpAddress, 45),
            UserAgent = Truncate(command.UserAgent, 512),
        };

        var lang = command.Language.ToCode();
        if (halfStarted is not null)
        {
            return await FinishPrepaidTrialAsync(halfStarted, consent, baseUrl, lang, cancellationToken);
        }

        if (request.MethodGroup == PaymentMethodGroup.Prepaid && trialDays > 0)
        {
            return await StartPrepaidTrialAsync(account, consent, tier, trialDays, baseUrl, lang, now, cancellationToken);
        }

        // The provider customer gets the profile country (else the billing country chosen here) as its address country, so
        // the hosted page pre-selects it instead of guessing one; the customer can still change it there.
        var profile = await profiles.GetAsync(userId, cancellationToken);
        var customerCountry = BillingCountry.Normalize(profile?.CountryCode) ?? country;
        var knownCustomer = await store.FindProviderCustomerIdAsync(userId, gateway.Provider, cancellationToken);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            new BillingCustomer(userId, account.Email, account.DisplayName, command.Language, Country: customerCountry), knownCustomer, cancellationToken);

        var session = await gateway.CreateCheckoutAsync(
            new CheckoutRequest(
                customerId,
                tier,
                period,
                request.MethodGroup,
                new CheckoutMetadata(userId, consentId, tier, period, StartImmediately: true, account.PriceRegion),
                request.MethodGroup == PaymentMethodGroup.AutoRenew && trialDays > 0 ? trialDays : null,
                command.Language,
                country,
                $"{baseUrl}/{lang}/checkout/return?session_id={{CHECKOUT_SESSION_ID}}",
                $"{baseUrl}/{lang}/checkout?plan={Uri.EscapeDataString(PlanWireName(request.Plan))}&canceled=1",
                "checkout-" + consentId.ToString("N"),
                account.PriceRegion),
            cancellationToken);

        consent.CheckoutId = session.CheckoutId;
        await store.AddConsentAsync(consent, cancellationToken);

        return new StartCheckoutResponse(session.CheckoutId, session.Url.AbsoluteUri, Utc.From(session.ExpiresAt));
    }

    /// <summary>
    /// The prepaid trial (D5): a Trialing prepaid row without any provider object, access until the trial end, the trial
    /// marked used, the contract confirmed by e-mail. That e-mail has the link to pay for the year now; the billing job reminds
    /// those who have not paid. The consent is stored before the row, so a row never exists without the evidence for it.
    /// </summary>
    private async Task<StartCheckoutResponse> StartPrepaidTrialAsync(
        UserAccount account,
        ImmediateStartConsent consent,
        BillingTier tier,
        int trialDays,
        string baseUrl,
        string lang,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var reference = CheckoutGuards.TrialReferencePrefix + consent.Id.ToString("N");
        consent.CheckoutId = reference;
        await store.AddConsentAsync(consent, cancellationToken);

        var trialEnd = now.AddDays(trialDays);
        var added = await store.AddSubscriptionIfNewAsync(
            new Subscription
            {
                UserId = account.Id,
                Provider = gateway.Provider,
                ProviderCheckoutId = reference,
                RenewalMode = RenewalMode.Prepaid,
                PaymentMethodType = PaymentMethodType.BankTransfer,
                Tier = tier,
                Period = BillingPeriod.Yearly,
                Status = SubscriptionStatus.Trialing,
                ContractConcludedAt = now,
                ServiceStartedAt = now,
                CurrentPeriodStart = now,
                CurrentPeriodEnd = trialEnd,
                TrialEndsAt = trialEnd,
                WithdrawalDeadline = WithdrawalWindow.Deadline(now, options.Withdrawal.PeriodDays, options.Withdrawal.ResolveTimeZone()),
                Region = account.PriceRegion,
            },
            cancellationToken);
        return await FinishPrepaidTrialAsync(added.Row, consent, baseUrl, lang, cancellationToken);
    }

    /// <summary>
    /// Everything after the trial's row, for a new trial and for one whose first request stopped half way. Each step writes
    /// only what is missing; <c>TrialUsedAt</c> comes after the access and the audit row, because while it is empty
    /// <see cref="CheckoutGuards.FindHalfStartedTrialAsync"/> still finds the trial.
    /// </summary>
    /// <param name="subscription">The stored trial.</param>
    /// <param name="newConsent">This request's consent, used only when none was stored for the trial.</param>
    /// <param name="baseUrl">The web app's address.</param>
    /// <param name="lang">The language segment of the return page.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task<StartCheckoutResponse> FinishPrepaidTrialAsync(
        Subscription subscription, ImmediateStartConsent newConsent, string baseUrl, string lang, CancellationToken cancellationToken)
    {
        var reference = subscription.ProviderCheckoutId!;
        var trialEnd = subscription.TrialEndsAt!.Value;
        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken)
            ?? await store.FindConsentByCheckoutIdAsync(reference, cancellationToken);
        if (consent is null)
        {
            consent = newConsent;
            consent.CheckoutId = reference;
            await store.AddConsentAsync(consent, cancellationToken);
        }

        if (consent.SubscriptionId is null)
        {
            await store.LinkConsentAsync(consent.Id, subscription.Id, cancellationToken);
            consent.SubscriptionId = subscription.Id;
        }

        await access.GrantAsync(subscription, trialEnd, "trial", cancellationToken);
        await audit.WriteOnceAsync(
            new AuditEntry(
                subscription.UserId,
                AuditActions.BillingTrialStarted,
                "Subscription",
                subscription.Id.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["renewalMode"] = "prepaid",
                    ["trialEndsAt"] = Utc.From(trialEnd),
                })),
            cancellationToken);
        _ = await users.MarkTrialUsedAsync(subscription.UserId, subscription.ContractConcludedAt, cancellationToken);
        _ = await access.SendConfirmationAsync(subscription, consent, cancellationToken);

        return new StartCheckoutResponse(
            reference,
            $"{baseUrl}/{lang}/checkout/return?session_id={Uri.EscapeDataString(reference)}",
            Utc.From(subscription.ContractConcludedAt),
            Utc.From(trialEnd));
    }

    private static string PlanWireName(PlanChoice plan) => JsonNamingPolicy.CamelCase.ConvertName(plan.ToString());

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];
}

/// <summary>Gates and the quote mapping shared by the checkout handlers.</summary>
internal static class CheckoutGuards
{
    public static void RequireEnabled(BillingOptions options)
    {
        if (!options.CheckoutEnabled)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureDisabled, "Checkout is switched off.");
        }
    }

    /// <summary>How FridgeFork's own reference of a prepaid trial starts (it has no provider checkout).</summary>
    public const string TrialReferencePrefix = "trial_";

    /// <summary>
    /// The account's running prepaid trial of <paramref name="tier"/> that an earlier request started but did not finish: the
    /// row is there, but the trial is not marked as used or the account does not have the plan. Null for everything else, also
    /// for a trial that was started completely (the caller then answers 409 as for any running subscription).
    /// </summary>
    public static async Task<Subscription?> FindHalfStartedTrialAsync(
        IBillingStore store, UserAccount account, PaymentMethodGroup group, BillingTier tier, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (group != PaymentMethodGroup.Prepaid || (account.TrialUsedAt is not null && Roles.AtLeast(account.Roles, BillingPlans.LevelOf(tier))))
        {
            return null;
        }

        return await store.FindCurrentSubscriptionAsync(account.Id, cancellationToken) is
            {
                OrganizationId: null, RenewalMode: RenewalMode.Prepaid, Status: SubscriptionStatus.Trialing, TrialEndsAt: { } trialEnd,
            } current
            && trialEnd > nowUtc
            && current.Tier == tier
            && current.ProviderCheckoutId?.StartsWith(TrialReferencePrefix, StringComparison.Ordinal) == true
                ? current
                : null;
    }

    public static async Task RequireNoRunningSubscriptionAsync(
        IBillingStore store, SubscriptionWrites writes, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // Prepaid contracts that are over by the clock but not swept by the hourly billing job yet are ended here, newest first (an
        // account can have a refunded renewal and the finished year before it), then the account may buy again.
        while (await store.FindCurrentSubscriptionAsync(userId, cancellationToken) is { } current)
        {
            if (!await MarkIfFinishedAsync(store, current, nowUtc, cancellationToken))
            {
                throw new StateConflictException(BillingProblemCodes.SubscriptionExists, "The account already has a running subscription.");
            }

            // Decided again on the row under the customer lock: when a webhook changed it meanwhile (the trial was paid after
            // all), nothing is saved and the loop looks at it again. A prepaid start holds the "checkout-prepaid" lock here;
            // nobody takes the two in the other order.
            _ = await writes.WithCurrentAsync(
                current,
                async (row, ct) =>
                {
                    var finished = await MarkIfFinishedAsync(store, row, nowUtc, ct);
                    if (finished)
                    {
                        await store.UpdateSubscriptionAsync(row, ct);
                    }

                    return finished;
                },
                cancellationToken);
        }
    }

    /// <summary>Marks a prepaid contract that is over by the clock as Ended (in memory). False when it still runs.</summary>
    private static async Task<bool> MarkIfFinishedAsync(IBillingStore store, Subscription current, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (PrepaidYears.IsOver(current, nowUtc))
        {
            // A finished year: access already lapsed with ProExpiresAt.
        }
        else if (current is { RenewalMode: RenewalMode.Prepaid, Status: SubscriptionStatus.Trialing }
            && PrepaidYears.IsLapsedTrial(current, await store.FindInitialPaymentAsync(current.Id, cancellationToken), nowUtc))
        {
            current.CanceledAt ??= current.TrialEndsAt; // a trial that ended unpaid
        }
        else if (current is { RenewalMode: RenewalMode.Prepaid, Status: SubscriptionStatus.PendingStart }
            && PrepaidYears.IsRefundedBeforeStart(current, await store.FindInitialPaymentAsync(current.Id, cancellationToken), nowUtc))
        {
            current.CanceledAt ??= nowUtc; // a renewal refunded in full before its start
        }
        else
        {
            return false;
        }

        current.Status = SubscriptionStatus.Ended;
        return true;
    }

    public static CheckoutQuoteResponse Response(
        PlanChoice plan,
        PaymentMethodGroup group,
        string country,
        BillingPeriod period,
        TaxQuote quote,
        WithdrawalOptions withdrawal,
        Language language,
        DateTime nowUtc,
        int trialDays)
    {
        var deadline = WithdrawalWindow.Deadline(nowUtc, withdrawal.PeriodDays, withdrawal.ResolveTimeZone());
        return new CheckoutQuoteResponse(
            plan,
            group,
            BillingPlans.MethodsOf(group),
            country,
            quote.Currency,
            quote.AmountNet,
            quote.Vat,
            quote.VatRatePercent,
            quote.AmountGross,
            period == BillingPeriod.Yearly ? "year" : "month",
            group == PaymentMethodGroup.AutoRenew,
            CompensationMayApply: false,
            ConsentWording.CurrentVersion,
            ConsentWording.Text(language, compensationMayApply: false),
            Utc.From(deadline),
            Math.Max(0, trialDays),
            trialDays > 0 ? Utc.From(nowUtc.AddDays(trialDays)) : null);
    }
}
