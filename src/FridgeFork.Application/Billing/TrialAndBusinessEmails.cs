using System.Globalization;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>
/// The reminder before an auto-renewing free trial ends (sent on <c>customer.subscription.trial_will_end</c>, three days
/// before): the trial end date, the amount incl. VAT that will be charged then, and how to cancel. Plain text, bg / en / fi.
/// DRAFT: needs lawyer review.
/// </summary>
public static class TrialEndingEmail
{
    private sealed record Texts(string Subject, string Body, string PerMonth, string PerYear);

    private static readonly Texts Bg = new(
        "Безплатният Ви пробен период FridgeFork {0} изтича на {1}",
        "Здравейте,\n\nБезплатният Ви пробен период FridgeFork {0} изтича на {1}. Тогава ще бъдат таксувани {2} {3} (с ДДС) и абонаментът ще продължи автоматично.\n\nНе искате да продължите? Прекратете абонамента в профила си преди тази дата и няма да бъдете таксувани: {4}\n\nНомер на договора: {5}\n\nFridgeFork",
        "на месец",
        "на година");

    private static readonly Texts En = new(
        "Your free FridgeFork {0} trial ends on {1}",
        "Hello,\n\nYour free FridgeFork {0} trial ends on {1}. Then {2} {3} (VAT included) will be charged and the subscription continues automatically.\n\nDon't want to continue? Cancel in your account before that date and nothing will be charged: {4}\n\nContract reference: {5}\n\nFridgeFork",
        "per month",
        "per year");

    private static readonly Texts Fi = new(
        "Maksuton FridgeFork {0} -kokeilujaksosi päättyy {1}",
        "Hei,\n\nMaksuton FridgeFork {0} -kokeilujaksosi päättyy {1}. Silloin veloitetaan {2} {3} (sis. ALV) ja tilaus jatkuu automaattisesti.\n\nEtkö halua jatkaa? Peruuta tilaus tililläsi ennen tätä päivää, niin mitään ei veloiteta: {4}\n\nSopimusnumero: {5}\n\nFridgeFork",
        "kuukaudessa",
        "vuodessa");

    /// <summary>Builds the e-mail. <paramref name="baseUrl"/> is the web app (no trailing slash).</summary>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        BillingPeriod period,
        DateTime trialEndsAtUtc,
        decimal amountGross,
        string currency,
        string contractRef,
        TimeZoneInfo timeZone,
        string baseUrl,
        string? cancelUrl = null)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var when = BillingEmailFormat.Local(trialEndsAtUtc, timeZone, culture);
        var account = cancelUrl ?? $"{baseUrl}/{language.ToCode()}/account?tab=plan";
        return new EmailMessage(
            to,
            string.Format(CultureInfo.InvariantCulture, t.Subject, tier, when),
            string.Format(
                CultureInfo.InvariantCulture,
                t.Body,
                tier,
                when,
                BillingEmailFormat.Money(amountGross, currency, culture),
                period == BillingPeriod.Yearly ? t.PerYear : t.PerMonth,
                account,
                contractRef),
            HtmlBody: null);
    }
}

/// <summary>
/// The pay link of a prepaid free trial (D5), e-mailed on trial days 4 and 6: the trial end, the yearly amount incl. VAT,
/// and the link (<c>GET /api/v1/billing/renew?token=…</c>). Nothing is charged automatically. Plain text, bg / en / fi.
/// </summary>
public static class PrepaidTrialPaymentEmail
{
    private sealed record Texts(string Subject, string Body);

    private static readonly Texts Bg = new(
        "Безплатният Ви пробен период FridgeFork {0} изтича на {1}",
        "Здравейте,\n\nБезплатният Ви пробен период FridgeFork {0} изтича на {1}. Той не се подновява автоматично и нищо не се таксува без Вашето действие.\n\nЗа да продължите, платете предплатената година ({2} с ДДС) тук; годината започва, когато пробният период изтече: {3}\n\nАко не платите, достъпът Ви приключва на {1}.\n\nНомер на договора: {4}\n\nFridgeFork");

    private static readonly Texts En = new(
        "Your free FridgeFork {0} trial ends on {1}",
        "Hello,\n\nYour free FridgeFork {0} trial ends on {1}. It does not renew automatically and nothing is charged without your action.\n\nTo continue, pay for the prepaid year ({2} incl. VAT) here; the year starts when the trial ends: {3}\n\nIf you do not pay, your access ends on {1}.\n\nContract reference: {4}\n\nFridgeFork");

    private static readonly Texts Fi = new(
        "Maksuton FridgeFork {0} -kokeilujaksosi päättyy {1}",
        "Hei,\n\nMaksuton FridgeFork {0} -kokeilujaksosi päättyy {1}. Se ei uusiudu automaattisesti, eikä mitään veloiteta ilman toimenpidettäsi.\n\nJatkaaksesi maksa ennakkoon maksettava vuosi ({2} sis. ALV) täällä; vuosi alkaa, kun kokeilujakso päättyy: {3}\n\nJos et maksa, käyttöoikeutesi päättyy {1}.\n\nSopimusnumero: {4}\n\nFridgeFork");

    /// <summary>Builds the e-mail.</summary>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        DateTime trialEndsAtUtc,
        decimal yearlyGross,
        string currency,
        string payUrl,
        string contractRef,
        TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(payUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var when = BillingEmailFormat.Local(trialEndsAtUtc, timeZone, culture);
        return new EmailMessage(
            to,
            string.Format(CultureInfo.InvariantCulture, t.Subject, tier, when),
            string.Format(CultureInfo.InvariantCulture, t.Body, tier, when, BillingEmailFormat.Money(yearlyGross, currency, culture), payUrl, contractRef),
            HtmlBody: null);
    }
}

/// <summary>The facts of a Business offer, for <see cref="BusinessCheckoutEmail"/>.</summary>
/// <param name="OrganizationName">The organization.</param>
/// <param name="Kitchens">Paid kitchens.</param>
/// <param name="Period">Monthly or yearly.</param>
/// <param name="UnitGross">The price of one kitchen per period, incl. VAT where VAT applies.</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="TrialDays">The free trial in days, or 0 (the organization had a Business trial before).</param>
/// <param name="CheckoutUrl">The signed checkout link.</param>
/// <param name="LinkExpiresAtUtc">When the link stops working.</param>
/// <param name="TimeZone">Whose local time the dates are shown in.</param>
public sealed record BusinessOffer(
    string OrganizationName,
    int Kitchens,
    BillingPeriod Period,
    decimal UnitGross,
    string Currency,
    int TrialDays,
    string CheckoutUrl,
    DateTime LinkExpiresAtUtc,
    TimeZoneInfo TimeZone);

/// <summary>
/// The Business checkout link a SuperAdmin sends to an organization's company admin (D3, sales-led): kitchens, the price per
/// kitchen and the total per period, the free trial, the onboarding fee note (invoiced separately, never part of checkout)
/// and the link with its expiry. Plain text, bg / en / fi. DRAFT: needs review.
/// </summary>
public static class BusinessCheckoutEmail
{
    private sealed record Texts(
        string Subject,
        string Intro,
        string Kitchens,
        string Price,
        string PerMonth,
        string PerYear,
        string Trial,
        string NoTrial,
        string Onboarding,
        string Link,
        string Expires,
        string Footer);

    private static readonly Texts Bg = new(
        "Вашият абонамент FridgeFork Business за {0}",
        "Здравейте,\n\nПодготвихме абонамента FridgeFork Business за {0}. Завършете поръчката чрез защитената връзка по-долу; там можете да въведете фирмените данни и ДДС номера си.",
        "Кухни: {0}",
        "Цена: {0} на кухня {1}, общо {2} {1}",
        "на месец",
        "на година",
        "Първите {0} дни са безплатни; първото плащане е след края на пробния период, освен ако не прекратите преди това.",
        "Плащането започва веднага.",
        "+ еднократна такса за въвеждане, фактурирана отделно.",
        "Завършете поръчката тук: {0}",
        "Връзката е валидна до {0}.",
        "FridgeFork");

    private static readonly Texts En = new(
        "Your FridgeFork Business subscription for {0}",
        "Hello,\n\nWe have prepared the FridgeFork Business subscription for {0}. Complete it through the secure link below; there you can enter your company details and VAT number.",
        "Kitchens: {0}",
        "Price: {0} per kitchen {1}, {2} {1} in total",
        "per month",
        "per year",
        "The first {0} days are free; the first charge comes after the trial unless you cancel before.",
        "Billing starts at once.",
        "+ a one-off onboarding fee, invoiced separately.",
        "Complete your order here: {0}",
        "The link works until {0}.",
        "FridgeFork");

    private static readonly Texts Fi = new(
        "FridgeFork Business -tilauksenne: {0}",
        "Hei,\n\nOlemme valmistelleet FridgeFork Business -tilauksen yritykselle {0}. Viimeistelkää tilaus alla olevan suojatun linkin kautta; siellä voitte antaa yrityksen tiedot ja ALV-tunnuksen.",
        "Keittiöt: {0}",
        "Hinta: {0} keittiöltä {1}, yhteensä {2} {1}",
        "kuukaudessa",
        "vuodessa",
        "Ensimmäiset {0} päivää ovat maksuttomia; ensimmäinen veloitus tulee kokeilujakson jälkeen, ellette peruuta sitä ennen.",
        "Laskutus alkaa heti.",
        "+ kertaluonteinen käyttöönottomaksu, laskutetaan erikseen.",
        "Viimeistelkää tilaus täällä: {0}",
        "Linkki toimii {0} asti.",
        "FridgeFork");

    /// <summary>Builds the e-mail.</summary>
    public static EmailMessage Create(string to, Language language, BusinessOffer offer)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(offer);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var per = offer.Period == BillingPeriod.Yearly ? t.PerYear : t.PerMonth;
        var lines = new List<string>
        {
            F(t.Intro, offer.OrganizationName),
            string.Empty,
            F(t.Kitchens, offer.Kitchens),
            F(t.Price,
                BillingEmailFormat.Money(offer.UnitGross, offer.Currency, culture),
                per,
                BillingEmailFormat.Money(offer.UnitGross * offer.Kitchens, offer.Currency, culture)),
            offer.TrialDays > 0 ? F(t.Trial, offer.TrialDays) : t.NoTrial,
            t.Onboarding,
            string.Empty,
            F(t.Link, offer.CheckoutUrl),
            F(t.Expires, BillingEmailFormat.Local(offer.LinkExpiresAtUtc, offer.TimeZone, culture)),
            string.Empty,
            t.Footer,
        };
        return new EmailMessage(to, F(t.Subject, offer.OrganizationName), string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}
