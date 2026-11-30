using System.Text.RegularExpressions;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>A price question for the checkout page (<c>POST /api/v1/me/billing/checkout-quote</c>).</summary>
/// <param name="Plan"><c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>.</param>
/// <param name="MethodGroup"><c>autoRenew</c> (card, Klarna, SEPA) or <c>prepaid</c> (MobilePay, bank transfer; yearly only).</param>
/// <param name="Country">The billing country, ISO 3166-1 alpha-2 (e.g. <c>FI</c>); decides the VAT.</param>
public sealed record CheckoutQuoteRequest(PlanChoice Plan, PaymentMethodGroup MethodGroup, string Country);

/// <summary>Starts a checkout (<c>POST /api/v1/me/billing/checkout</c>).</summary>
/// <param name="Plan"><c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c> or <c>premiumYearly</c>.</param>
/// <param name="MethodGroup"><c>autoRenew</c> or <c>prepaid</c> (yearly only).</param>
/// <param name="Country">The billing country, ISO 3166-1 alpha-2.</param>
/// <param name="StartNow">
/// The state of the "start now" box when the buyer pressed Pay. True: access and the first charge start at once. False: they
/// wait until the 14-day withdrawal period is over (auto-renew: a trial until then; prepaid: paid now, access later).
/// </param>
/// <param name="WordingVersion">The <c>wordingVersion</c> of the quote whose <c>startNowText</c> was shown.</param>
public sealed record StartCheckoutRequest(PlanChoice Plan, PaymentMethodGroup MethodGroup, string Country, bool StartNow, string WordingVersion);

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
/// <param name="AmountNet">Price without VAT, per period.</param>
/// <param name="Vat">VAT.</param>
/// <param name="VatRatePercent">VAT rate, e.g. 25.5.</param>
/// <param name="AmountGross">The total charged per period (incl. VAT). Show this as the price.</param>
/// <param name="Period"><c>month</c> or <c>year</c>.</param>
/// <param name="RenewsAutomatically">True for <c>autoRenew</c>; prepaid years do not renew (a reminder e-mail comes before the end).</param>
/// <param name="StartNowDefaultTicked">The initial state of the "start now" box: render it like this, never hard-code it.</param>
/// <param name="CompensationMayApply">True when withdrawing after an early start may cost a proportionate amount (shown in <paramref name="StartNowText"/>).</param>
/// <param name="WordingVersion">Send this back in <c>POST /me/billing/checkout</c>.</param>
/// <param name="StartNowText">The box's text in the request language, plain text: show it exactly (it is what the consent stores a hash of).</param>
/// <param name="WithdrawalDeadline">When the withdrawal period would end for a purchase made now (UTC).</param>
/// <param name="DeferredStartAt">When access and the first charge start if the box is unticked (UTC): just after the deadline.</param>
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
    bool StartNowDefaultTicked,
    bool CompensationMayApply,
    string WordingVersion,
    string StartNowText,
    DateTimeOffset WithdrawalDeadline,
    DateTimeOffset DeferredStartAt);

/// <summary>A started checkout: send the browser to <paramref name="RedirectUrl"/>.</summary>
/// <param name="CheckoutId">The provider's session id (the return page gets it as <c>session_id</c>).</param>
/// <param name="RedirectUrl">The hosted payment page.</param>
/// <param name="ExpiresAt">When the payment page stops working (UTC).</param>
public sealed record StartCheckoutResponse(string CheckoutId, string RedirectUrl, DateTimeOffset ExpiresAt);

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
/// not while a subscription runs (409 <c>subscription-exists</c>). Makes one provider call (the tax calculation).
/// </summary>
public sealed class GetCheckoutQuoteHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IUserAccounts accounts,
    ICurrentUser caller,
    BillingOptions options,
    TimeProvider timeProvider)
{
    public async Task<CheckoutQuoteResponse> HandleAsync(CheckoutQuoteRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        CheckoutGuards.RequireEnabled(options);
        var account = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        CheckoutEligibility.Require(account);
        await CheckoutGuards.RequireNoRunningSubscriptionAsync(store, userId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        var (tier, period) = BillingPlans.Of(request.Plan) ?? throw new ValidationException([new ValidationFailure("plan", "'plan' must be a paid plan.")]);
        var country = request.Country.ToUpperInvariant();
        var quote = await gateway.QuoteAsync(new QuoteRequest(tier, period, request.MethodGroup, country), cancellationToken);
        return CheckoutGuards.Response(request.Plan, request.MethodGroup, country, period, quote, options.Withdrawal, language, timeProvider.GetUtcNow().UtcDateTime);
    }
}

/// <summary>
/// Use case: starts a hosted checkout and stores the "start now" consent first (append-only evidence).
/// <list type="number">
/// <item>Same gates as <see cref="GetCheckoutQuoteHandler"/>; the prepaid group on a monthly plan is 400; an outdated
/// <c>wordingVersion</c> is 400 <c>consent-wording-outdated</c>.</item>
/// <item>The provider customer is reused or created (bank transfer needs one), then the price is quoted again.</item>
/// <item>The consent row: <c>Ticked</c> = <c>startNow</c>, <c>InitiallyTicked</c> = <c>Billing:Withdrawal:StartNowDefaultTicked</c>,
/// the wording version and the SHA-256 of the exact text, the quoted total, language, IP and user agent.</item>
/// <item>Not starting now: auto-renew gets a trial until the withdrawal deadline (no charge, no access before it);
/// prepaid pays now and starts at the deadline (<c>ServiceStartsAt</c>, set when the contract is concluded).</item>
/// </list>
/// Nothing is granted here: access starts only from a verified, paid webhook.
/// </summary>
public sealed class StartCheckoutHandler(
    IPaymentGateway gateway,
    IBillingStore store,
    IUserAccounts accounts,
    ICurrentUser caller,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider)
{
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

        var account = await accounts.FindByIdAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        CheckoutEligibility.Require(account);
        await CheckoutGuards.RequireNoRunningSubscriptionAsync(store, userId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        var (tier, period) = BillingPlans.Of(request.Plan) ?? throw new ValidationException([new ValidationFailure("plan", "'plan' must be a paid plan.")]);
        var baseUrl = app.NormalizedBaseUrl()
            ?? throw new InvalidOperationException("App:PublicWebBaseUrl is required for the checkout return links.");
        var country = request.Country.ToUpperInvariant();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var knownCustomer = await store.FindProviderCustomerIdAsync(userId, gateway.Provider, cancellationToken);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            new BillingCustomer(userId, account.Email, account.DisplayName, command.Language), knownCustomer, cancellationToken);
        var quote = await gateway.QuoteAsync(new QuoteRequest(tier, period, request.MethodGroup, country), cancellationToken);

        var compensationMayApply = ConsentWording.CompensationMayApply(options.Withdrawal);
        var text = ConsentWording.Text(command.Language, compensationMayApply);
        var consentId = Guid.CreateVersion7();

        // Auto-renew without "start now": a trial until the withdrawal deadline. The deadline is the end of a local day, so
        // computing it from the session's latest completion time keeps the trial from ending before the real deadline.
        DateTime? trialEndsAt = null;
        if (!request.StartNow && request.MethodGroup == PaymentMethodGroup.AutoRenew)
        {
            var latestCompletion = now.AddMinutes(Math.Clamp(options.Stripe.CheckoutSessionMinutes, 30, 1440));
            trialEndsAt = WithdrawalWindow.Deadline(latestCompletion, options.Withdrawal.PeriodDays, options.Withdrawal.ResolveTimeZone()).AddTicks(1);
        }

        var lang = command.Language.ToCode();
        var session = await gateway.CreateCheckoutAsync(
            new CheckoutRequest(
                customerId,
                tier,
                period,
                request.MethodGroup,
                new CheckoutMetadata(userId, consentId, tier, period, request.StartNow),
                trialEndsAt,
                command.Language,
                country,
                $"{baseUrl}/{lang}/checkout/return?session_id={{CHECKOUT_SESSION_ID}}",
                $"{baseUrl}/{lang}/checkout?plan={Uri.EscapeDataString(PlanWireName(request.Plan))}&canceled=1",
                "checkout-" + consentId.ToString("N")),
            cancellationToken);

        await store.AddConsentAsync(
            new ImmediateStartConsent
            {
                Id = consentId,
                UserId = userId,
                CheckoutId = session.CheckoutId,
                Ticked = request.StartNow,
                InitiallyTicked = options.Withdrawal.StartNowDefaultTicked,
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
            },
            cancellationToken);

        return new StartCheckoutResponse(session.CheckoutId, session.Url.AbsoluteUri, Utc.From(session.ExpiresAt));
    }

    private static string PlanWireName(PlanChoice plan) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(plan.ToString());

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

    public static async Task RequireNoRunningSubscriptionAsync(IBillingStore store, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var current = await store.FindCurrentSubscriptionAsync(userId, cancellationToken);
        if (current is { RenewalMode: RenewalMode.Prepaid, Status: SubscriptionStatus.Active, CurrentPeriodEnd: { } end } && end <= nowUtc)
        {
            // A prepaid year that is over but not yet swept by the billing job: end it now, then the account may buy again.
            current.Status = SubscriptionStatus.Ended;
            await store.UpdateSubscriptionAsync(current, cancellationToken);
            current = await store.FindCurrentSubscriptionAsync(userId, cancellationToken);
        }

        if (current is not null)
        {
            throw new StateConflictException(BillingProblemCodes.SubscriptionExists, "The account already has a running subscription.");
        }
    }

    public static CheckoutQuoteResponse Response(
        PlanChoice plan,
        PaymentMethodGroup group,
        string country,
        BillingPeriod period,
        TaxQuote quote,
        WithdrawalOptions withdrawal,
        Language language,
        DateTime nowUtc)
    {
        var compensationMayApply = ConsentWording.CompensationMayApply(withdrawal);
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
            withdrawal.StartNowDefaultTicked,
            compensationMayApply,
            ConsentWording.CurrentVersion,
            ConsentWording.Text(language, compensationMayApply),
            Utc.From(deadline),
            Utc.From(deadline.AddTicks(1)));
    }
}
