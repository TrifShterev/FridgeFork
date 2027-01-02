using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>Stable <c>code</c> values of billing problems (Problem Details <c>code</c> extension).</summary>
public static class BillingProblemCodes
{
    /// <summary>The account already has a running subscription (409).</summary>
    public const string SubscriptionExists = "subscription-exists";

    /// <summary>There is no running subscription to change (409).</summary>
    public const string NoSubscription = "no-subscription";

    /// <summary>A prepaid year does not renew, so there is nothing to cancel (409).</summary>
    public const string SubscriptionNotRenewing = "subscription-not-renewing";

    /// <summary>Resume needs a subscription that was cancelled at period end (409).</summary>
    public const string SubscriptionNotCanceled = "subscription-not-canceled";

    /// <summary>A subscription cancelled at period end never renews, so it cannot move to Pro at the next renewal (409).</summary>
    public const string SubscriptionCanceled = "subscription-canceled";

    /// <summary>Staff (Admin+, Owners) do not buy plans (403).</summary>
    public const string PlanNotPurchasable = "plan-not-purchasable";

    /// <summary>The consent wording the client showed is not the current one (400).</summary>
    public const string ConsentWordingOutdated = "consent-wording-outdated";

    /// <summary>The prepaid group is yearly only (400).</summary>
    public const string PrepaidYearlyOnly = "prepaid-yearly-only";

    /// <summary>The payment provider failed (502).</summary>
    public const string PaymentProviderError = "payment-provider-error";

    /// <summary>Another change of the same subscription is still being saved: try again in a moment (503, <c>Retry-After</c>).</summary>
    public const string BillingBusy = "billing-busy";

    /// <summary>
    /// The provider's tax set-up is incomplete (Stripe Tax not activated): no VAT-inclusive price can be quoted or charged,
    /// so checkout is unavailable until an operator fixes it (503). Prices are never shown untaxed instead.
    /// </summary>
    public const string TaxNotConfigured = "tax-not-configured";

    /// <summary>
    /// The payment provider cannot tax or bill the given billing country (e.g. it needs more than a country, like a US
    /// postcode, or the country is not supported): choose another billing country (400). Nothing was charged.
    /// </summary>
    public const string BillingCountryUnsupported = "billing-country-unsupported";

    /// <summary>The 14-day withdrawal period of the contract is over (409).</summary>
    public const string WithdrawalPeriodOver = "withdrawal-period-over";

    /// <summary>
    /// The contract cannot be withdrawn from here: not a consumer contract (company member, staff), a renewal, or the
    /// subscription is not running (409).
    /// </summary>
    public const string WithdrawalNotEligible = "withdrawal-not-eligible";

    /// <summary>The account's plan comes from a running subscription: an admin cannot change the role by hand (409).</summary>
    public const string PlanManagedBySubscription = "plan-managed-by-subscription";

    /// <summary>The refund is more than what is left of the payment (409; <c>remaining</c> extension).</summary>
    public const string RefundExceedsRemaining = "refund-exceeds-remaining";

    /// <summary>The payment cannot be refunded through the provider (no payment reference) (409).</summary>
    public const string PaymentNotRefundable = "payment-not-refundable";

    /// <summary>
    /// The subscription belongs to an organization (Business, B2B): no consumer withdrawal, and only a SuperAdmin cancels or
    /// changes it (409).
    /// </summary>
    public const string OrganizationSubscription = "organization-subscription";

    /// <summary>The organization has no live Owner to send the Business checkout link to (409).</summary>
    public const string NoCompanyAdmin = "no-company-admin";

    /// <summary>The organization already has a running Business subscription (409).</summary>
    public const string BusinessSubscriptionExists = "business-subscription-exists";

    /// <summary>
    /// The organization's Business subscription is cancelled but still runs until its period (or trial) end (409;
    /// <c>endsAt</c> extension): a new checkout link can be sent after that.
    /// </summary>
    public const string BusinessSubscriptionEnding = "business-subscription-ending";

    /// <summary>The organization has no running Business subscription to change (409).</summary>
    public const string NoBusinessSubscription = "no-business-subscription";

    /// <summary>The organization is deactivated: no Business checkout can be sent or started (409).</summary>
    public const string OrganizationInactive = "organization-inactive";
}

/// <summary>Plan ↔ billing mappings.</summary>
public static class BillingPlans
{
    /// <summary>
    /// The tier and period of a <b>consumer</b> paid plan choice; null for <see cref="PlanChoice.Free"/>, the Business choices
    /// (sold to organizations through the Business checkout link, not the consumer checkout) or an unknown value.
    /// </summary>
    public static (BillingTier Tier, BillingPeriod Period)? Of(PlanChoice plan) => plan switch
    {
        PlanChoice.ProMonthly => (BillingTier.Pro, BillingPeriod.Monthly),
        PlanChoice.ProYearly => (BillingTier.Pro, BillingPeriod.Yearly),
        PlanChoice.PremiumMonthly => (BillingTier.Premium, BillingPeriod.Monthly),
        PlanChoice.PremiumYearly => (BillingTier.Premium, BillingPeriod.Yearly),
        _ => null,
    };

    /// <summary>The plan choice of a tier and period.</summary>
    public static PlanChoice ChoiceOf(BillingTier tier, BillingPeriod period) => (tier, period) switch
    {
        (BillingTier.Pro, BillingPeriod.Monthly) => PlanChoice.ProMonthly,
        (BillingTier.Pro, _) => PlanChoice.ProYearly,
        (BillingTier.Premium, BillingPeriod.Monthly) => PlanChoice.PremiumMonthly,
        (BillingTier.Premium, _) => PlanChoice.PremiumYearly,
        (BillingTier.Business, BillingPeriod.Monthly) => PlanChoice.BusinessMonthly,
        _ => PlanChoice.BusinessYearly,
    };

    /// <summary>
    /// The role-ladder level a personal paid tier grants. Business grants no role (it is a property of the organization), so
    /// it is never passed here.
    /// </summary>
    public static RoleLevel LevelOf(BillingTier tier) => tier == BillingTier.Premium ? RoleLevel.Premium : RoleLevel.Pro;

    /// <summary>The renewal mode of a payment-method group.</summary>
    public static RenewalMode ModeOf(PaymentMethodGroup group) => group == PaymentMethodGroup.Prepaid ? RenewalMode.Prepaid : RenewalMode.AutoRenew;

    /// <summary>The payment methods of a group, as shown to the buyer.</summary>
    public static IReadOnlyList<PaymentMethodType> MethodsOf(PaymentMethodGroup group) => group == PaymentMethodGroup.Prepaid
        ? [PaymentMethodType.MobilePay, PaymentMethodType.BankTransfer]
        : [PaymentMethodType.Card, PaymentMethodType.Klarna, PaymentMethodType.SepaDebit];

    /// <summary>Statuses of a subscription that is still running (in its trial, or waiting for a delayed first payment).</summary>
    public static bool IsRunning(SubscriptionStatus status) =>
        status is SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing or SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd;

    /// <summary>
    /// True when the subscription will renew at the end of its period (or trial): auto-renewing and not cancelled. A
    /// cancelled (<see cref="SubscriptionStatus.CancelAtPeriodEnd"/>, also during a trial), prepaid or finished subscription
    /// will not, so its access ends exactly at the period end (no <c>Billing:AccessGraceDays</c>).
    /// </summary>
    public static bool WillRenew(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.RenewalMode == RenewalMode.AutoRenew
            && subscription.Status is SubscriptionStatus.PendingStart or SubscriptionStatus.Trialing or SubscriptionStatus.Active;
    }

    /// <summary>
    /// True while the free trial still runs: its end lies ahead and the current period does not go past it. The end date alone
    /// is not enough: it stays set after the first charge, and when a trial is ended early it can still lie ahead, but the paid
    /// period then ends later. The status is not checked, so a trial that was cancelled counts too.
    /// </summary>
    public static bool InFreeTrial(Subscription subscription, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.TrialEndsAt is { } trialEnd
            && trialEnd > nowUtc
            && (subscription.CurrentPeriodEnd is null || subscription.CurrentPeriodEnd <= trialEnd);
    }

    /// <summary>True for an organization's (Business, B2B) subscription.</summary>
    public static bool IsOrganization(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.OrganizationId is not null;
    }

    /// <summary>409 <c>organization-subscription</c> for a Business subscription (consumer self-service never applies to it).</summary>
    public static void RejectOrganization(Subscription subscription)
    {
        if (IsOrganization(subscription))
        {
            throw new StateConflictException(
                BillingProblemCodes.OrganizationSubscription,
                "This is an organization's Business subscription: it has no consumer withdrawal, and only FridgeFork changes or cancels it.");
        }
    }

    /// <summary>The account may start a free trial: trials are on and the account never had one.</summary>
    public static bool TrialEligible(UserAccount account, PlansOptions plans)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(plans);
        return plans.TrialDays > 0 && account.TrialUsedAt is null;
    }

    /// <summary>The contract reference shown in e-mails and asked for by the public withdrawal form: the subscription id.</summary>
    public static string ContractRef(Guid subscriptionId) => subscriptionId.ToString("D");

    /// <summary>
    /// True when a tier's list price includes VAT. Pro and Premium (consumers) are <b>VAT-inclusive</b>: the buyer pays exactly
    /// the listed amount. Business is <b>VAT-exclusive</b> (B2B, decision L of 2026-12-15): the listed price per kitchen is net
    /// and VAT is added where it applies (e.g. Finland +25.5 %; an EU company with a valid VAT id: reverse charge, 0 %).
    /// </summary>
    public static bool PriceIncludesVat(BillingTier tier) => tier != BillingTier.Business;

    /// <summary>
    /// The unpaid invoice the subscription is waiting for (<see cref="Subscription.PaymentFailedAt"/>), only while the
    /// subscription runs; null otherwise (also for a stale value on an ended row).
    /// </summary>
    public static DateTime? OpenPaymentFailure(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return IsRunning(subscription.Status) ? subscription.PaymentFailedAt : null;
    }

    /// <summary>
    /// When the next automatic charge happens, if <paramref name="dueUtc"/> (the end of the trial or period) can be trusted: null
    /// when it is not ahead (the charge is due but its invoice has not been reported yet) or a failed payment is open (the
    /// provider retries at a time we do not know). No date is better than a wrong one.
    /// </summary>
    public static DateTime? NextCharge(Subscription subscription, DateTime? dueUtc, DateTime nowUtc) =>
        dueUtc > nowUtc && OpenPaymentFailure(subscription) is null ? dueUtc : null;

    /// <summary>The provider's hosted invoice URL when it is an absolute <c>https</c> URL (shown and e-mailed as a link), else null.</summary>
    public static string? SafePayUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;

    /// <summary>Forgets a failed payment (the invoice was paid, or the subscription ended or was withdrawn). True when something changed.</summary>
    public static bool ClearPaymentFailure(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.PaymentFailedAt is null && subscription.PaymentFailedInvoiceId is null)
        {
            return false;
        }

        subscription.PaymentFailedAt = null;
        subscription.PaymentFailedInvoiceId = null;
        return true;
    }
}

/// <summary>Who may buy a plan, shared by the quote and the checkout.</summary>
public static class CheckoutEligibility
{
    /// <summary>
    /// Throws when the account may not buy a plan: company members (403 <c>plan-managed-by-company</c>), Owners and
    /// Admin+ (403 <c>plan-not-purchasable</c>). Consumers only (CRD scope).
    /// </summary>
    public static void Require(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.OrganizationId is not null)
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanManagedByCompany, "The Owner manages this account's plan.");
        }

        if (Roles.IsCompanyAdmin(account.Roles) || Roles.AtLeast(account.Roles, RoleLevel.Admin))
        {
            throw new ActionForbiddenException(BillingProblemCodes.PlanNotPurchasable, "Staff accounts do not buy plans.");
        }
    }
}

/// <summary>
/// The "start now" information text, owned by the server so that what is shown is exactly what is hashed into
/// <see cref="ImmediateStartConsent.WordingTextHash"/>. Since the deferred start was removed (D7) there is no box: every
/// purchase starts at once (with the free trial when eligible), the text is shown as information next to Pay, and the
/// consent row is still stored (<c>Ticked</c> = <c>InitiallyTicked</c> = true), so the withdrawal rules engine is unchanged
/// and a withdrawal always refunds in full. DRAFT: needs lawyer review.
/// <para>
/// A stored consent names its version and the hash of its text, and the contract confirmation quotes that text. So a text that
/// was shown to buyers is never edited or removed: a changed text gets a new <see cref="CurrentVersion"/>, and the old one stays
/// in <see cref="Versions"/>, where <see cref="FindShown"/> still finds it.
/// </para>
/// </summary>
public static class ConsentWording
{
    /// <summary>The current wording version (also the first entry a lawyer would add to <c>ApprovedConsentWordingVersions</c>).</summary>
    public const string CurrentVersion = "2026-12-13";

    /// <summary>The wording of the former "start now" box (until the deferred start was removed).</summary>
    private const string StartNowBoxVersion = "2026-12-01";

    /// <summary>The current wording.</summary>
    private static readonly Dictionary<Language, (string Base, string Compensation)> Texts = new()
    {
        [Language.Bg] = (
            "Абонаментът Ви започва веднага (включително безплатният пробен период), преди края на 14-дневния срок за отказ. Въпреки това можете да се откажете от договора в рамките на 14 дни; отказ по време на безплатния пробен период не струва нищо.",
            " Ако се откажете, ще платите пропорционална сума за услугата, предоставена до момента на отказа."),
        [Language.En] = (
            "Your subscription starts at once (a free trial too), before the 14-day withdrawal period ends. You can still withdraw from the contract within 14 days; a withdrawal during the free trial costs nothing.",
            " If you withdraw, you pay a proportionate amount for the service supplied until you withdraw."),
        [Language.Fi] = (
            "Tilauksesi alkaa heti (myös maksuton kokeilujakso), ennen 14 päivän peruuttamisajan päättymistä. Voit silti peruuttaa sopimuksen 14 päivän kuluessa; peruutus maksuttoman kokeilujakson aikana ei maksa mitään.",
            " Jos peruutat, maksat suhteellisen osuuden peruuttamiseen asti toimitetusta palvelusta."),
    };

    /// <summary>Every wording ever shown, by version. Old ones are evidence: add, never change.</summary>
    private static readonly Dictionary<string, Dictionary<Language, (string Base, string Compensation)>> Versions = new(StringComparer.Ordinal)
    {
        [CurrentVersion] = Texts,
        [StartNowBoxVersion] = new()
        {
            [Language.Bg] = (
                "Искам абонаментът ми да започне веднага, преди края на 14-дневния срок за отказ. Разбирам, че мога да се откажа от договора в рамките на 14 дни.",
                " Ако се откажа, ще платя пропорционална сума за услугата, предоставена до момента на отказа."),
            [Language.En] = (
                "I want my subscription to start now, before the 14-day withdrawal period ends. I understand that I can still withdraw from the contract within 14 days.",
                " If I withdraw, I will pay a proportionate amount for the service supplied until I withdraw."),
            [Language.Fi] = (
                "Haluan tilaukseni alkavan heti, ennen 14 päivän peruuttamisajan päättymistä. Ymmärrän, että voin silti peruuttaa sopimuksen 14 päivän kuluessa.",
                " Jos peruutan, maksan suhteellisen osuuden peruuttamiseen asti toimitetusta palvelusta."),
        },
    };

    /// <summary>
    /// The exact text a buyer was shown: the one of <paramref name="version"/> in <paramref name="language"/> (with or without
    /// the compensation sentence) whose hash is <paramref name="textHash"/>. Null when the version is unknown or no text of it
    /// has that hash: then nobody can say what was shown, and nothing may be quoted.
    /// </summary>
    public static string? FindShown(string version, Language language, string textHash)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!Versions.TryGetValue(version, out var texts) || !texts.TryGetValue(language, out var text))
        {
            return null;
        }

        return new[] { text.Base, text.Base + text.Compensation }
            .FirstOrDefault(shown => string.Equals(Hash(shown), textHash, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The version stored on the consent of the payment for a prepaid year after its free trial, made through the e-mailed
    /// pay link (no box was shown). Never an approved wording, so a withdrawal is refunded in full.
    /// </summary>
    public const string TrialPayLinkVersion = "trial-pay-link-1";

    private static readonly Dictionary<Language, string> TrialPayTexts = new()
    {
        [Language.Bg] = "Плащане на предплатената година след безплатния пробен период чрез връзката в имейла: платената година започва, когато пробният период изтече (или веднага, ако вече е изтекъл). Можете да се откажете в рамките на 14 дни от началото на пробния период и ще получите обратно цялата сума.",
        [Language.En] = "Payment for the prepaid year after the free trial, through the e-mailed link: the paid year starts when the trial ends (or at once if it has already ended). You can withdraw within 14 days of the start of the trial and get the full amount back.",
        [Language.Fi] = "Ennakkoon maksetun vuoden maksu maksuttoman kokeilujakson jälkeen sähköpostin linkin kautta: maksettu vuosi alkaa, kun kokeilujakso päättyy (tai heti, jos se on jo päättynyt). Voit peruuttaa 14 päivän kuluessa kokeilujakson alusta ja saat koko summan takaisin.",
    };

    /// <summary>The note stored (hashed) for the payment of a prepaid trial through the pay link.</summary>
    public static string TrialPayText(Language language) => TrialPayTexts.TryGetValue(language, out var t) ? t : TrialPayTexts[Language.Bg];

    /// <summary>
    /// The version stored on the consent of a prepaid renewal bought through the reminder link (no box was shown). It is
    /// never an approved wording, so such a contract never qualifies for compensation: a withdrawal is refunded in full.
    /// </summary>
    public const string RenewalLinkVersion = "renewal-link-1";

    private static readonly Dictionary<Language, string> RenewalTexts = new()
    {
        [Language.Bg] = "Подновяване чрез връзката в напомнянето: новата предплатена година започва, когато изтече текущата (или веднага, ако вече е изтекла). Можете да се откажете в рамките на 14 дни и ще получите обратно цялата сума.",
        [Language.En] = "Renewal through the reminder link: the new prepaid year starts when the current year ends (or at once if it has already ended). You can withdraw within 14 days and get the full amount back.",
        [Language.Fi] = "Uusinta muistutuslinkin kautta: uusi ennakkoon maksettu vuosi alkaa, kun nykyinen vuosi päättyy (tai heti, jos se on jo päättynyt). Voit peruuttaa 14 päivän kuluessa ja saat koko summan takaisin.",
    };

    /// <summary>The note stored (hashed) and e-mailed for a renewal through the reminder link.</summary>
    public static string RenewalText(Language language) => RenewalTexts.TryGetValue(language, out var t) ? t : RenewalTexts[Language.Bg];

    /// <summary>The box text in <paramref name="language"/>, with the compensation sentence only when compensation can apply.</summary>
    public static string Text(Language language, bool compensationMayApply)
    {
        var (text, compensation) = Texts.TryGetValue(language, out var t) ? t : Texts[Language.Bg];
        return compensationMayApply ? text + compensation : text;
    }

    /// <summary>Lower-case hex SHA-256 of the UTF-8 text (64 chars).</summary>
    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    /// <summary>
    /// Whether a consent given now could ever lead to a deduction: the option is on, the box is <b>not</b> pre-ticked (so
    /// ticking it is an express request) and the current wording is approved. The W2c withdrawal processor re-checks each
    /// stored consent on its own.
    /// </summary>
    public static bool CompensationMayApply(WithdrawalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ProportionateCompensationEnabled
            && !options.StartNowDefaultTicked
            && options.ApprovedConsentWordingVersions.Contains(CurrentVersion, StringComparer.Ordinal);
    }
}
