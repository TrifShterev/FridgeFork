using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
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

    /// <summary>Staff (Admin+, company admins) do not buy plans (403).</summary>
    public const string PlanNotPurchasable = "plan-not-purchasable";

    /// <summary>The consent wording the client showed is not the current one (400).</summary>
    public const string ConsentWordingOutdated = "consent-wording-outdated";

    /// <summary>The prepaid group is yearly only (400).</summary>
    public const string PrepaidYearlyOnly = "prepaid-yearly-only";

    /// <summary>The payment provider failed (502).</summary>
    public const string PaymentProviderError = "payment-provider-error";

    /// <summary>
    /// The provider's tax set-up is incomplete (Stripe Tax not activated): no VAT-inclusive price can be quoted or charged,
    /// so checkout is unavailable until an operator fixes it (503). Prices are never shown untaxed instead.
    /// </summary>
    public const string TaxNotConfigured = "tax-not-configured";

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
}

/// <summary>Plan ↔ billing mappings.</summary>
public static class BillingPlans
{
    /// <summary>The tier and period of a paid plan choice; null for <see cref="PlanChoice.Free"/> or an unknown value.</summary>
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
        _ => PlanChoice.PremiumYearly,
    };

    /// <summary>The role-ladder level a paid tier grants.</summary>
    public static RoleLevel LevelOf(BillingTier tier) => tier == BillingTier.Premium ? RoleLevel.Premium : RoleLevel.Pro;

    /// <summary>The renewal mode of a payment-method group.</summary>
    public static RenewalMode ModeOf(PaymentMethodGroup group) => group == PaymentMethodGroup.Prepaid ? RenewalMode.Prepaid : RenewalMode.AutoRenew;

    /// <summary>The payment methods of a group, as shown to the buyer.</summary>
    public static IReadOnlyList<PaymentMethodType> MethodsOf(PaymentMethodGroup group) => group == PaymentMethodGroup.Prepaid
        ? [PaymentMethodType.MobilePay, PaymentMethodType.BankTransfer]
        : [PaymentMethodType.Card, PaymentMethodType.Klarna, PaymentMethodType.SepaDebit];

    /// <summary>Statuses of a subscription that is still running (or waiting for its deferred start).</summary>
    public static bool IsRunning(SubscriptionStatus status) =>
        status is SubscriptionStatus.PendingStart or SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd;

    /// <summary>The contract reference shown in e-mails and asked for by the public withdrawal form: the subscription id.</summary>
    public static string ContractRef(Guid subscriptionId) => subscriptionId.ToString("D");
}

/// <summary>Who may buy a plan, shared by the quote and the checkout.</summary>
public static class CheckoutEligibility
{
    /// <summary>
    /// Throws when the account may not buy a plan: company members (403 <c>plan-managed-by-company</c>), company admins and
    /// Admin+ (403 <c>plan-not-purchasable</c>). Consumers only (CRD scope).
    /// </summary>
    public static void Require(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.OrganizationId is not null)
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanManagedByCompany, "The company admin manages this account's plan.");
        }

        if (Roles.IsCompanyAdmin(account.Roles) || Roles.AtLeast(account.Roles, RoleLevel.Admin))
        {
            throw new ActionForbiddenException(BillingProblemCodes.PlanNotPurchasable, "Staff accounts do not buy plans.");
        }
    }
}

/// <summary>
/// The "start now" consent box text, owned by the server so that what is shown is exactly what is hashed into
/// <see cref="ImmediateStartConsent.WordingTextHash"/>. DRAFT: needs lawyer review. A changed text gets a new
/// <see cref="CurrentVersion"/>.
/// </summary>
public static class ConsentWording
{
    /// <summary>The current wording version (also the first entry a lawyer would add to <c>ApprovedConsentWordingVersions</c>).</summary>
    public const string CurrentVersion = "2026-12-01";

    private static readonly Dictionary<Language, (string Base, string Compensation)> Texts = new()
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
    };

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
