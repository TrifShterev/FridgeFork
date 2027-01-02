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
/// <param name="ConsentText">
/// The exact consent text the buyer saw (only when <paramref name="StartsNow"/>), or null when it is not known: the e-mail then
/// says that the service was asked to start at once, without a quote.
/// </param>
/// <param name="TimeZone">Whose local time the dates are shown in.</param>
/// <param name="StartNote">When set (a renewal through the reminder link), shown instead of the consent / deferred-start line.</param>
/// <param name="TrialEndsAtUtc">When the free trial ends (UTC), or null without a running one: adds the trial lines.</param>
/// <param name="TrialPayUrl">
/// Prepaid trial only: the signed link to pay for the year now. Null when there is nothing to pay any more (paid already, the
/// trial is over) or the contract is no prepaid trial: then the trial lines of a prepaid contract stay out too.
/// </param>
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
    DateTime? TrialEndsAtUtc = null,
    string? TrialPayUrl = null);

/// <summary>
/// The durable-medium confirmation of a subscription contract (CRD art. 8(7)) in bg, en and fi: plan, total incl. VAT,
/// period, renewal and cancellation terms, the withdrawal right with links to the withdrawal function and the model form,
/// and the consent statement or the deferred start date. For a prepaid free trial also the link to pay for the year at once
/// (on its own line) and what happens then. Plain text. DRAFT: needs lawyer review.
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
        string StartedNow,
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
        "Вие поискахте услугата да започне веднага.",
        "Достъпът и първото плащане започват след края на срока за отказ: {0}.",
        "Безплатен пробен период до {0}. Тогава ще бъдат таксувани {1}, освен ако не прекратите абонамента преди това в профила си.",
        "Безплатният Ви пробен период е до {0}. Можете да платите годината още сега чрез тази връзка:\n{1}\nПлатената година започва, когато пробният период изтече, така че не губите нито един ден от него. Нищо не се таксува автоматично. Ако годината не бъде платена дотогава, достъпът Ви приключва.",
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
        "You asked for the service to start immediately.",
        "Access and the first charge start after the withdrawal period ends: {0}.",
        "Free trial until {0}. Then {1} will be charged unless you cancel before that in your account.",
        "Your free trial runs until {0}. You can pay for the year now with this link:\n{1}\nThe paid year starts when the trial ends, so you lose no trial day. Nothing is charged automatically. If the year is not paid by then, your access ends.",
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
        "Pyysit palvelun alkavan heti.",
        "Käyttö ja ensimmäinen veloitus alkavat peruuttamisajan päätyttyä: {0}.",
        "Maksuton kokeilujakso {0} asti. Silloin veloitetaan {1}, ellet peruuta sitä ennen tililläsi.",
        "Maksuton kokeilujaksosi kestää {0} asti. Voit maksaa vuoden jo nyt tämän linkin kautta:\n{1}\nMaksettu vuosi alkaa, kun kokeilujakso päättyy, joten et menetä yhtään kokeilupäivää. Mitään ei veloiteta automaattisesti. Jos vuotta ei ole maksettu siihen mennessä, käyttöoikeutesi päättyy.",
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
            if (contract.Mode == RenewalMode.AutoRenew)
            {
                lines.Add(F(t.TrialAutoRenew, trialEndText, BillingEmailFormat.Money(contract.TotalGross, contract.Currency, culture)));
            }
            else if (contract.TrialPayUrl is { Length: > 0 } payUrl)
            {
                lines.Add(string.Empty);
                lines.Add(F(t.TrialPrepaid, trialEndText, payUrl));
            }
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
            : contract.StartsNow
            ? string.IsNullOrEmpty(contract.ConsentText) ? t.StartedNow : F(t.ConsentGiven, contract.ConsentText)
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

/// <summary>
/// The confirmation that the renewal is on again after a cancellation, in bg, en and fi: the plan, the next charge (during the
/// free trial: the trial end, and that nothing is charged before it), how to cancel again and the contract reference.
/// </summary>
public static class SubscriptionResumedEmail
{
    private sealed record Texts(string Subject, string Hello, string Resumed, string NextCharge, string TrialRuns, string Cancel, string Reference);

    private static readonly Texts Bg = new(
        "Абонаментът Ви за FridgeFork продължава",
        "Здравейте,",
        "Възобновихте абонамента си FridgeFork {0}. Той отново се подновява автоматично.",
        "Следващото плащане ще бъде таксувано на {0}.",
        "Безплатният Ви пробен период продължава до {0}. Преди това няма да бъдете таксувани; първото плащане е тогава.",
        "Можете да прекратите абонамента отново по всяко време в профила си: {0}",
        "Номер на договора: {0}");

    private static readonly Texts En = new(
        "Your FridgeFork subscription continues",
        "Hello,",
        "You resumed your FridgeFork {0} subscription. It renews automatically again.",
        "The next charge is on {0}.",
        "Your free trial runs until {0}. Nothing is charged before then; the first charge is at that time.",
        "You can cancel again at any time in your account: {0}",
        "Contract reference: {0}");

    private static readonly Texts Fi = new(
        "FridgeFork-tilauksesi jatkuu",
        "Hei,",
        "Jatkoit FridgeFork {0} -tilaustasi. Se uusiutuu taas automaattisesti.",
        "Seuraava veloitus on {0}.",
        "Maksuton kokeilujaksosi jatkuu {0} asti. Sitä ennen mitään ei veloiteta; ensimmäinen veloitus on silloin.",
        "Voit peruuttaa tilauksen uudelleen milloin tahansa tililläsi: {0}",
        "Sopimusnumero: {0}");

    /// <summary>Builds the e-mail.</summary>
    /// <param name="to">The recipient.</param>
    /// <param name="language">The language.</param>
    /// <param name="tier">The plan the account has.</param>
    /// <param name="nextChargeUtc">When the next charge happens (UTC); null leaves the sentence out (the date is not known).</param>
    /// <param name="freeTrial">
    /// True only when the free trial still runs until <paramref name="nextChargeUtc"/>: the text promises that nothing is charged
    /// before it.
    /// </param>
    /// <param name="contractRef">The contract reference.</param>
    /// <param name="timeZone">Whose local time the date is shown in.</param>
    /// <param name="baseUrl">The web app (no trailing slash).</param>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        DateTime? nextChargeUtc,
        bool freeTrial,
        string contractRef,
        TimeZoneInfo timeZone,
        string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var resumed = F(t.Resumed, tier);
        if (nextChargeUtc is { } next)
        {
            resumed += " " + F(freeTrial ? t.TrialRuns : t.NextCharge, BillingEmailFormat.Local(next, timeZone, BillingEmailFormat.Culture(language)));
        }

        string[] lines =
        [
            t.Hello,
            string.Empty,
            resumed,
            string.Empty,
            F(t.Cancel, $"{baseUrl}/{language.ToString().ToLowerInvariant()}/account?tab=plan"),
            string.Empty,
            F(t.Reference, contractRef),
            string.Empty,
            "FridgeFork",
        ];
        return new EmailMessage(to, t.Subject, string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}

/// <summary>
/// After an account was deleted while its plan still renewed, in bg, en and fi: the plan will not renew and nothing is charged
/// again; while the contract can still be withdrawn with a refund, until when and where (the public form, because the customer
/// cannot sign in any more); the contract reference.
/// </summary>
public static class AccountDeletedPlanEmail
{
    private sealed record Texts(string Subject, string Hello, string Deleted, string Withdraw, string Reference);

    private static readonly Texts Bg = new(
        "Абонаментът Ви за FridgeFork няма да се поднови",
        "Здравейте,",
        "Профилът Ви във FridgeFork беше изтрит. Абонаментът Ви {0} няма да се поднови и повече няма да бъдете таксувани.",
        "Все още можете да се откажете от договора до {0} и да получите парите си обратно: {1}",
        "Номер на договора: {0}");

    private static readonly Texts En = new(
        "Your FridgeFork subscription will not renew",
        "Hello,",
        "Your FridgeFork account was deleted. Your {0} subscription will not renew, and you will not be charged again.",
        "You can still withdraw from the contract until {0} and get your money back: {1}",
        "Contract reference: {0}");

    private static readonly Texts Fi = new(
        "FridgeFork-tilauksesi ei uusiudu",
        "Hei,",
        "FridgeFork-tilisi on poistettu. {0}-tilauksesi ei uusiudu, eikä sinulta veloiteta enää mitään.",
        "Voit vielä peruuttaa sopimuksen {0} asti ja saada rahasi takaisin: {1}",
        "Sopimusnumero: {0}");

    /// <summary>Builds the e-mail.</summary>
    /// <param name="to">The recipient.</param>
    /// <param name="language">The language.</param>
    /// <param name="tier">The plan the account had.</param>
    /// <param name="withdrawUntilUtc">
    /// The withdrawal deadline (UTC), only when a withdrawal now gives money back; null leaves the sentence out.
    /// </param>
    /// <param name="contractRef">The contract reference (the withdrawal form asks for it).</param>
    /// <param name="timeZone">Whose local time the date is shown in.</param>
    /// <param name="baseUrl">The web app (no trailing slash).</param>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        DateTime? withdrawUntilUtc,
        string contractRef,
        TimeZoneInfo timeZone,
        string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var lines = new List<string> { t.Hello, string.Empty, F(t.Deleted, tier), string.Empty };
        if (withdrawUntilUtc is { } until)
        {
            lines.Add(F(
                t.Withdraw,
                BillingEmailFormat.Local(until, timeZone, BillingEmailFormat.Culture(language)),
                $"{baseUrl}/{language.ToString().ToLowerInvariant()}/withdraw"));
            lines.Add(string.Empty);
        }

        lines.Add(F(t.Reference, contractRef));
        lines.Add(string.Empty);
        lines.Add("FridgeFork");
        return new EmailMessage(to, t.Subject, string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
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
