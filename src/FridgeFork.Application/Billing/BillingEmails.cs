using System.Globalization;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>The facts of a concluded contract, for the confirmation e-mail.</summary>
/// <param name="ContractRef">The contract reference (asked for by the public withdrawal form).</param>
/// <param name="Tier">Pro or Premium.</param>
/// <param name="Period">Monthly or yearly.</param>
/// <param name="Mode">Auto-renewing or prepaid.</param>
/// <param name="TotalGross">The total per period incl. VAT.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="ConcludedAtUtc">When the contract was concluded.</param>
/// <param name="WithdrawalDeadlineUtc">The end of the withdrawal period.</param>
/// <param name="StartsNow">The buyer asked for an immediate start (the box was ticked).</param>
/// <param name="ConsentText">The exact consent text the buyer saw (only when <paramref name="StartsNow"/>).</param>
/// <param name="TimeZone">Whose local time the dates are shown in.</param>
/// <param name="StartNote">When set (a renewal through the reminder link), shown instead of the consent / deferred-start line.</param>
/// <param name="TrialEndsAtUtc">When the free trial ends (UTC), or null without a trial: adds the trial line.</param>
public sealed record ContractConfirmation(
    string ContractRef,
    BillingTier Tier,
    BillingPeriod Period,
    RenewalMode Mode,
    decimal TotalGross,
    string Currency,
    DateTime ConcludedAtUtc,
    DateTime WithdrawalDeadlineUtc,
    bool StartsNow,
    string? ConsentText,
    TimeZoneInfo TimeZone,
    string? StartNote = null,
    DateTime? TrialEndsAtUtc = null);

/// <summary>
/// The durable-medium confirmation of a subscription contract (CRD art. 8(7)) in bg, en and fi: plan, total incl. VAT,
/// period, renewal and cancellation terms, the withdrawal right with links to the withdrawal function and the model form,
/// and the consent statement or the deferred start date. Plain text. DRAFT: needs lawyer review.
/// </summary>
public static class SubscriptionConfirmationEmail
{
    private sealed record Texts(
        string Subject,
        string Intro,
        string Plan,
        string Total,
        string PerMonth,
        string PerYear,
        string Renews,
        string Prepaid,
        string Cancel,
        string Withdrawal,
        string ModelForm,
        string ConsentGiven,
        string DeferredStart,
        string TrialAutoRenew,
        string TrialPrepaid,
        string Reference,
        string Concluded,
        string Footer);

    private static readonly Texts Bg = new(
        "Потвърждение на абонамента Ви за FridgeFork",
        "Здравейте,\n\nБлагодарим Ви! Това е потвърждението на договора Ви. Запазете този имейл.",
        "План: {0}",
        "Обща сума с ДДС: {0}",
        "на месец",
        "на година",
        "Абонаментът се подновява автоматично в края на всеки период, докато не го прекратите. Можете да го прекратите по всяко време в профила си; достъпът остава до края на платения период.",
        "Това е предплатена година без автоматично подновяване. Преди края й ще получите имейл с връзка за плащане на нова година.",
        "Прекратяване: {0}",
        "Право на отказ: можете да се откажете от договора без да посочвате причина до {0}. Използвайте бутона „Откажи се от договора тук“ в профила си: {1}",
        "Или изпратете ни формуляра за отказ (образец): {0}",
        "Вие поискахте услугата да започне веднага, с този текст: „{0}“",
        "Достъпът и първото плащане започват след края на срока за отказ: {0}.",
        "Безплатен пробен период до {0}. Тогава ще бъдат таксувани {1}, освен ако не прекратите абонамента преди това в профила си.",
        "Безплатен пробен период до {0}. За да продължите след него, платете годината чрез връзката, която ще Ви изпратим по имейл; нищо не се таксува автоматично.",
        "Номер на договора: {0}",
        "Сключен на: {0}",
        "FridgeFork");

    private static readonly Texts En = new(
        "Your FridgeFork subscription is confirmed",
        "Hello,\n\nThank you! This e-mail confirms your contract. Please keep it.",
        "Plan: {0}",
        "Total incl. VAT: {0}",
        "per month",
        "per year",
        "The subscription renews automatically at the end of each period until you cancel it. You can cancel at any time in your account; access continues until the end of the paid period.",
        "This is a prepaid year with no automatic renewal. Before it ends you will get an e-mail with a link to pay for a new year.",
        "Cancel: {0}",
        "Right of withdrawal: you can withdraw from this contract without giving a reason until {0}. Use the \"Withdraw from contract here\" button in your account: {1}",
        "Or send us the model withdrawal form: {0}",
        "You asked for the service to start immediately, with this text: \"{0}\"",
        "Access and the first charge start after the withdrawal period ends: {0}.",
        "Free trial until {0}. Then {1} will be charged unless you cancel before that in your account.",
        "Free trial until {0}. To continue after it, pay for the year through the link we will e-mail you; nothing is charged automatically.",
        "Contract reference: {0}",
        "Concluded on: {0}",
        "FridgeFork");

    private static readonly Texts Fi = new(
        "FridgeFork-tilauksesi on vahvistettu",
        "Hei,\n\nKiitos! Tämä sähköposti vahvistaa sopimuksesi. Säilytä se.",
        "Tilaus: {0}",
        "Yhteensä sis. ALV: {0}",
        "kuukaudessa",
        "vuodessa",
        "Tilaus uusiutuu automaattisesti jokaisen jakson lopussa, kunnes peruutat sen. Voit peruuttaa milloin tahansa tililläsi; käyttö jatkuu maksetun jakson loppuun.",
        "Tämä on ennakkoon maksettu vuosi, joka ei uusiudu automaattisesti. Ennen sen päättymistä saat sähköpostin, jossa on linkki uuden vuoden maksamiseen.",
        "Peruutus: {0}",
        "Peruuttamisoikeus: voit peruuttaa sopimuksen syytä ilmoittamatta {0} asti. Käytä tililläsi painiketta \"Peruuta sopimus tästä\": {1}",
        "Tai lähetä meille peruuttamislomake (malli): {0}",
        "Pyysit palvelun alkavan heti tällä tekstillä: \"{0}\"",
        "Käyttö ja ensimmäinen veloitus alkavat peruuttamisajan päätyttyä: {0}.",
        "Maksuton kokeilujakso {0} asti. Silloin veloitetaan {1}, ellet peruuta sitä ennen tililläsi.",
        "Maksuton kokeilujakso {0} asti. Jatkaaksesi sen jälkeen maksa vuosi sähköpostitse lähettämämme linkin kautta; mitään ei veloiteta automaattisesti.",
        "Sopimusnumero: {0}",
        "Tehty: {0}",
        "FridgeFork");

    /// <summary>Builds the e-mail. <paramref name="baseUrl"/> is the web app (no trailing slash).</summary>
    public static EmailMessage Create(string to, Language language, ContractConfirmation contract, string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var lang = language.ToString().ToLowerInvariant();
        var account = $"{baseUrl}/{lang}/account?tab=plan";
        var form = $"{baseUrl}/{lang}/withdraw";

        var lines = new List<string>
        {
            t.Intro,
            string.Empty,
            F(t.Plan, $"FridgeFork {contract.Tier} ({(contract.Period == BillingPeriod.Yearly ? t.PerYear : t.PerMonth)})"),
            F(t.Total, $"{BillingEmailFormat.Money(contract.TotalGross, contract.Currency, culture)} {(contract.Period == BillingPeriod.Yearly ? t.PerYear : t.PerMonth)}"),
            contract.Mode == RenewalMode.AutoRenew ? t.Renews : t.Prepaid,
        };
        if (contract.TrialEndsAtUtc is { } trialEnd)
        {
            var trialEndText = BillingEmailFormat.Local(trialEnd, contract.TimeZone, culture);
            lines.Add(contract.Mode == RenewalMode.AutoRenew
                ? F(t.TrialAutoRenew, trialEndText, BillingEmailFormat.Money(contract.TotalGross, contract.Currency, culture))
                : F(t.TrialPrepaid, trialEndText));
        }

        if (contract.Mode == RenewalMode.AutoRenew)
        {
            lines.Add(F(t.Cancel, account));
        }

        lines.Add(string.Empty);
        lines.Add(F(t.Withdrawal, BillingEmailFormat.Local(contract.WithdrawalDeadlineUtc, contract.TimeZone, culture), account));
        lines.Add(F(t.ModelForm, form));
        lines.Add(string.Empty);
        lines.Add(contract.StartNote is { Length: > 0 } note ? note
            : contract.StartsNow && !string.IsNullOrEmpty(contract.ConsentText)
            ? F(t.ConsentGiven, contract.ConsentText)
            : F(t.DeferredStart, BillingEmailFormat.Local(contract.WithdrawalDeadlineUtc.AddTicks(1), contract.TimeZone, culture)));
        lines.Add(string.Empty);
        lines.Add(F(t.Reference, contract.ContractRef));
        lines.Add(F(t.Concluded, BillingEmailFormat.Local(contract.ConcludedAtUtc, contract.TimeZone, culture)));
        lines.Add(string.Empty);
        lines.Add(t.Footer);

        return new EmailMessage(to, t.Subject, string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}

/// <summary>
/// The cancellation confirmation (renewal stopped, access until the period end) in bg, en and fi. Cancelled during the free
/// trial, it says that the trial is cancelled and that nothing will be charged.
/// </summary>
public static class CancellationConfirmedEmail
{
    /// <summary><c>Cancelled</c> or, during the free trial, <c>TrialCancelled</c> ({0} = the plan, {1} = the access end) fills {0} of <c>Body</c>.</summary>
    private sealed record Texts(string Subject, string Body, string Cancelled, string TrialCancelled);

    private static readonly Texts Bg = new(
        "Абонаментът Ви за FridgeFork е прекратен",
        "Здравейте,\n\n{0}\n\nПромяна на решението: можете да подновите абонамента в профила си до тази дата: {1}\n\nНомер на договора: {2}\n\nFridgeFork",
        "Прекратихте абонамента си FridgeFork {0}. Той няма да се поднови. Достъпът Ви остава до {1}.",
        "Прекратихте безплатния си пробен период FridgeFork {0}. Няма да бъдете таксувани. Достъпът Ви остава до {1}.");

    private static readonly Texts En = new(
        "Your FridgeFork subscription is cancelled",
        "Hello,\n\n{0}\n\nChanged your mind? You can resume it in your account until then: {1}\n\nContract reference: {2}\n\nFridgeFork",
        "You cancelled your FridgeFork {0} subscription. It will not renew. Your access continues until {1}.",
        "You cancelled your free FridgeFork {0} trial. Nothing will be charged. Your access continues until {1}.");

    private static readonly Texts Fi = new(
        "FridgeFork-tilauksesi on peruutettu",
        "Hei,\n\n{0}\n\nMuutitko mielesi? Voit jatkaa tilausta tililläsi siihen asti: {1}\n\nSopimusnumero: {2}\n\nFridgeFork",
        "Peruutit FridgeFork {0} -tilauksesi. Se ei uusiudu. Käyttöoikeutesi jatkuu {1} asti.",
        "Peruutit maksuttoman FridgeFork {0} -kokeilujaksosi. Mitään ei veloiteta. Käyttöoikeutesi jatkuu {1} asti.");

    /// <summary>
    /// Builds the e-mail. <paramref name="freeTrial"/> is true only when the free trial still runs and nothing will be charged:
    /// the text promises that.
    /// </summary>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        DateTime accessUntilUtc,
        string contractRef,
        TimeZoneInfo timeZone,
        string baseUrl,
        bool freeTrial = false)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var account = $"{baseUrl}/{language.ToString().ToLowerInvariant()}/account?tab=plan";
        var cancelled = string.Format(
            CultureInfo.InvariantCulture,
            freeTrial ? t.TrialCancelled : t.Cancelled,
            tier,
            BillingEmailFormat.Local(accessUntilUtc, timeZone, culture));
        var body = string.Format(CultureInfo.InvariantCulture, t.Body, cancelled, account, contractRef);
        return new EmailMessage(to, t.Subject, body, HtmlBody: null);
    }
}

/// <summary>Formatting shared by the billing e-mails.</summary>
internal static class BillingEmailFormat
{
    public static CultureInfo Culture(Language language) => language switch
    {
        Language.En => CultureInfo.GetCultureInfo("en-IE"),
        Language.Fi => CultureInfo.GetCultureInfo("fi-FI"),
        _ => CultureInfo.GetCultureInfo("bg-BG"),
    };

    public static string Money(decimal amount, string currency, CultureInfo culture) =>
        string.Create(culture, $"{amount:N2} {currency}");

    /// <summary>The time in <paramref name="timeZone"/>, e.g. <c>2026-12-15 23:59 (Europe/Helsinki)</c>.</summary>
    public static string Local(DateTime utc, TimeZoneInfo timeZone, CultureInfo culture)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), timeZone);
        return string.Create(culture, $"{local:yyyy-MM-dd HH:mm} ({timeZone.Id})");
    }

    /// <summary>The local date only, e.g. <c>2026-12-15</c>.</summary>
    public static string LocalDate(DateTime utc, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), timeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The UTC time to the second, e.g. <c>2026-12-01 09:14:03</c>.</summary>
    public static string UtcText(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
