using System.Globalization;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>The facts of a received withdrawal notice, for the acknowledgement e-mail.</summary>
/// <param name="ContractRef">The contract reference.</param>
/// <param name="ReceivedAtUtc">When the notice was received.</param>
/// <param name="Status">How it was processed.</param>
/// <param name="RefundAmount">What will be refunded, or null.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="RefundDueByUtc">The latest refund date, or null.</param>
/// <param name="WithdrawalDeadlineUtc">The contract's withdrawal deadline, or null.</param>
/// <param name="RejectedReason">For <see cref="WithdrawalStatus.Rejected"/>: a <see cref="BillingProblemCodes"/> value.</param>
/// <param name="PaidWithKlarna">The contract was paid with Klarna (the linked-credit note).</param>
/// <param name="TimeZone">Whose local time the dates are shown in (UTC is shown too).</param>
public sealed record WithdrawalAcknowledgement(
    string ContractRef,
    DateTime ReceivedAtUtc,
    WithdrawalStatus Status,
    decimal? RefundAmount,
    string Currency,
    DateTime? RefundDueByUtc,
    DateTime? WithdrawalDeadlineUtc,
    string? RejectedReason,
    bool PaidWithKlarna,
    TimeZoneInfo TimeZone);

/// <summary>
/// The durable-medium acknowledgement of a withdrawal notice (CRD art. 11a(3)): the date <b>and time</b> of receipt (local
/// Helsinki time and UTC), the contract, and what happens next. Plain text, bg / en / fi. DRAFT: needs lawyer review.
/// </summary>
public static class WithdrawalReceivedEmail
{
    private sealed record Texts(
        string Subject,
        string Received,
        string Refund,
        string RefundPending,
        string NoPayment,
        string Ended,
        string PeriodOver,
        string NotEligible,
        string Klarna,
        string Reference,
        string Footer);

    private static readonly Texts Bg = new(
        "Получихме отказа Ви от договора с FridgeFork",
        "Здравейте,\n\nПолучихме уведомлението Ви за отказ от договор {0} на {1} ({2} UTC).",
        "Ще възстановим {0} по първоначалния начин на плащане най-късно до {1}.",
        "Ще възстановим {0} по първоначалния начин на плащане най-късно до {1}. Ще Ви уведомим, когато сумата бъде изпратена.",
        "Все още не е имало плащане, затова няма сума за възстановяване. Абонаментът е прекратен и нищо няма да бъде таксувано.",
        "Платеният Ви план е прекратен.",
        "14-дневният срок за отказ от този договор изтече на {0}. Ще прегледаме уведомлението Ви и ще Ви отговорим.",
        "Отказът от този договор не може да бъде обработен автоматично (фирмените профили и подновяванията не са обхванати). Ще прегледаме уведомлението Ви и ще Ви отговорим.",
        "Ако сте платили с Klarna, отказът от този договор прекратява и свързания договор за кредит с Klarna.",
        "Номер на договора: {0}",
        "FridgeFork");

    private static readonly Texts En = new(
        "We received your withdrawal from your FridgeFork contract",
        "Hello,\n\nWe received your notice of withdrawal from contract {0} on {1} ({2} UTC).",
        "We will refund {0} to your original payment method by {1} at the latest.",
        "We will refund {0} to your original payment method by {1} at the latest. We will let you know when it has been sent.",
        "Nothing had been charged yet, so there is nothing to refund. The subscription has ended and nothing will be charged.",
        "Your paid plan has ended.",
        "The 14-day withdrawal period for this contract ended on {0}. We will review your notice and reply to you.",
        "This withdrawal cannot be processed automatically (company accounts and renewals are not covered). We will review your notice and reply to you.",
        "If you paid with Klarna, withdrawing from this contract also ends the linked Klarna credit agreement.",
        "Contract reference: {0}",
        "FridgeFork");

    private static readonly Texts Fi = new(
        "Vastaanotimme FridgeFork-sopimuksesi peruutuksen",
        "Hei,\n\nVastaanotimme ilmoituksesi sopimuksen {0} peruuttamisesta {1} ({2} UTC).",
        "Palautamme {0} alkuperäiselle maksutavallesi viimeistään {1}.",
        "Palautamme {0} alkuperäiselle maksutavallesi viimeistään {1}. Ilmoitamme, kun palautus on lähetetty.",
        "Veloitusta ei ollut vielä tehty, joten palautettavaa ei ole. Tilaus on päättynyt eikä mitään veloiteta.",
        "Maksullinen tilauksesi on päättynyt.",
        "Tämän sopimuksen 14 päivän peruuttamisaika päättyi {0}. Käsittelemme ilmoituksesi ja vastaamme sinulle.",
        "Tätä peruutusta ei voi käsitellä automaattisesti (yritystilit ja uusinnat eivät kuulu siihen). Käsittelemme ilmoituksesi ja vastaamme sinulle.",
        "Jos maksoit Klarnalla, sopimuksen peruuttaminen päättää myös siihen liittyvän Klarna-luottosopimuksen.",
        "Sopimusnumero: {0}",
        "FridgeFork");

    /// <summary>Builds the e-mail.</summary>
    public static EmailMessage Create(string to, Language language, WithdrawalAcknowledgement ack)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(ack);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var lines = new List<string>
        {
            F(t.Received, ack.ContractRef, BillingEmailFormat.Local(ack.ReceivedAtUtc, ack.TimeZone, culture), BillingEmailFormat.UtcText(ack.ReceivedAtUtc)),
            string.Empty,
        };

        switch (ack.Status)
        {
            case WithdrawalStatus.Refunded when ack.RefundAmount is > 0m && ack.RefundDueByUtc is { } due:
                lines.Add(F(t.Refund, BillingEmailFormat.Money(ack.RefundAmount.Value, ack.Currency, culture), BillingEmailFormat.LocalDate(due, ack.TimeZone)));
                lines.Add(t.Ended);
                break;
            case WithdrawalStatus.Received when ack.RefundAmount is > 0m && ack.RefundDueByUtc is { } due:
                lines.Add(F(t.RefundPending, BillingEmailFormat.Money(ack.RefundAmount.Value, ack.Currency, culture), BillingEmailFormat.LocalDate(due, ack.TimeZone)));
                lines.Add(t.Ended);
                break;
            case WithdrawalStatus.NoPayment:
                lines.Add(t.NoPayment);
                break;
            case WithdrawalStatus.Rejected when ack.RejectedReason == BillingProblemCodes.WithdrawalPeriodOver && ack.WithdrawalDeadlineUtc is { } deadline:
                lines.Add(F(t.PeriodOver, BillingEmailFormat.Local(deadline, ack.TimeZone, culture)));
                break;
            case WithdrawalStatus.Rejected:
                lines.Add(t.NotEligible);
                break;
            default:
                lines.Add(t.Ended);
                break;
        }

        if (ack.PaidWithKlarna && ack.Status != WithdrawalStatus.Rejected)
        {
            lines.Add(string.Empty);
            lines.Add(t.Klarna);
        }

        lines.Add(string.Empty);
        lines.Add(F(t.Reference, ack.ContractRef));
        lines.Add(string.Empty);
        lines.Add(t.Footer);
        return new EmailMessage(to, t.Subject, string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}

/// <summary>The facts of an issued refund, for <see cref="RefundIssuedEmail"/>.</summary>
/// <param name="ContractRef">The contract reference.</param>
/// <param name="Kind">Withdrawal, service defect or goodwill.</param>
/// <param name="PaidGross">What the payment was.</param>
/// <param name="Compensation">What was kept for the service already supplied (withdrawal only; else 0).</param>
/// <param name="Refund">What is refunded now.</param>
/// <param name="Currency">ISO 4217.</param>
public sealed record RefundNotice(string ContractRef, RefundKind Kind, decimal PaidGross, decimal Compensation, decimal Refund, string Currency);

/// <summary>The refund e-mail, with the compensation breakdown (bg / en / fi, plain text). DRAFT: needs lawyer review.</summary>
public static class RefundIssuedEmail
{
    private sealed record Texts(
        string Subject,
        string Intro,
        string Paid,
        string Compensation,
        string Refund,
        string Withdrawal,
        string Defect,
        string Goodwill,
        string Reason,
        string Reference,
        string Footer);

    private static readonly Texts Bg = new(
        "Възстановяване на сума от FridgeFork",
        "Здравейте,\n\nВъзстановихме {0} по първоначалния Ви начин на плащане. Сумата може да пристигне до 10 банкови дни.",
        "Платено: {0}",
        "Удръжка за вече предоставената услуга: {0}",
        "Възстановена сума: {0}",
        "отказ от договора",
        "намаление на цената поради несъответствие на услугата",
        "възстановяване по добра воля",
        "Основание: {0}",
        "Номер на договора: {0}",
        "FridgeFork");

    private static readonly Texts En = new(
        "Your FridgeFork refund",
        "Hello,\n\nWe have refunded {0} to your original payment method. It can take up to 10 banking days to arrive.",
        "Paid: {0}",
        "Deduction for the service already supplied: {0}",
        "Refund: {0}",
        "withdrawal from the contract",
        "price reduction for a service defect",
        "goodwill refund",
        "Reason: {0}",
        "Contract reference: {0}",
        "FridgeFork");

    private static readonly Texts Fi = new(
        "FridgeFork-palautuksesi",
        "Hei,\n\nPalautimme {0} alkuperäiselle maksutavallesi. Palautuksen saapuminen voi kestää enintään 10 pankkipäivää.",
        "Maksettu: {0}",
        "Vähennys jo toimitetusta palvelusta: {0}",
        "Palautus: {0}",
        "sopimuksen peruuttaminen",
        "hinnanalennus palvelun virheen vuoksi",
        "hyvityspalautus",
        "Peruste: {0}",
        "Sopimusnumero: {0}",
        "FridgeFork");

    /// <summary>Builds the e-mail.</summary>
    public static EmailMessage Create(string to, Language language, RefundNotice notice)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(notice);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        string Money(decimal amount) => BillingEmailFormat.Money(amount, notice.Currency, culture);
        var kind = notice.Kind switch
        {
            RefundKind.Withdrawal => t.Withdrawal,
            RefundKind.ServiceDefect => t.Defect,
            _ => t.Goodwill,
        };

        var lines = new List<string> { F(t.Intro, Money(notice.Refund)), string.Empty, F(t.Paid, Money(notice.PaidGross)) };
        if (notice.Kind == RefundKind.Withdrawal)
        {
            lines.Add(F(t.Compensation, Money(notice.Compensation)));
        }

        lines.Add(F(t.Refund, Money(notice.Refund)));
        lines.Add(F(t.Reason, kind));
        lines.Add(string.Empty);
        lines.Add(F(t.Reference, notice.ContractRef));
        lines.Add(string.Empty);
        lines.Add(t.Footer);
        return new EmailMessage(to, t.Subject, string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}

/// <summary>The reminder before a prepaid year ends, with the renewal link (bg / en / fi, plain text).</summary>
public static class PrepaidRenewalReminderEmail
{
    private sealed record Texts(string Subject, string Body);

    private static readonly Texts Bg = new(
        "Предплатената Ви година FridgeFork {0} изтича скоро",
        "Здравейте,\n\nПредплатената Ви година FridgeFork {0} изтича на {1}. Тя не се подновява автоматично.\n\nЗа да продължите, платете нова година тук (новата година започва, когато изтече текущата): {2}\n\nНомер на договора: {3}\n\nFridgeFork");

    private static readonly Texts En = new(
        "Your prepaid FridgeFork {0} year ends soon",
        "Hello,\n\nYour prepaid FridgeFork {0} year ends on {1}. It does not renew automatically.\n\nTo continue, pay for a new year here (it starts when the current year ends): {2}\n\nContract reference: {3}\n\nFridgeFork");

    private static readonly Texts Fi = new(
        "Ennakkoon maksettu FridgeFork {0} -vuotesi päättyy pian",
        "Hei,\n\nEnnakkoon maksettu FridgeFork {0} -vuotesi päättyy {1}. Se ei uusiudu automaattisesti.\n\nJatkaaksesi maksa uusi vuosi täällä (se alkaa, kun nykyinen vuosi päättyy): {2}\n\nSopimusnumero: {3}\n\nFridgeFork");

    /// <summary>Builds the e-mail.</summary>
    public static EmailMessage Create(string to, Language language, BillingTier tier, DateTime endsAtUtc, string renewUrl, string contractRef, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(renewUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        return new EmailMessage(
            to,
            string.Format(CultureInfo.InvariantCulture, t.Subject, tier),
            string.Format(CultureInfo.InvariantCulture, t.Body, tier, BillingEmailFormat.Local(endsAtUtc, timeZone, culture), renewUrl, contractRef),
            HtmlBody: null);
    }
}
