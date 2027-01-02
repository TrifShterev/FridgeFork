using System.Globalization;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Billing;

/// <summary>
/// The reminder before an auto-renewing free trial ends (sent on <c>customer.subscription.trial_will_end</c>, three days
/// before): the trial end date, the amount that will be charged then (Pro / Premium: incl. VAT; Business: excl. VAT, VAT
/// added where it applies), and how to cancel. When a move to another plan waits for the trial end, it names both plans: the
/// one of the trial and the one that starts and is charged then. Plain text, bg / en / fi. DRAFT: needs lawyer review.
/// </summary>
public static class TrialEndingEmail
{
    /// <summary><c>Charge</c> ({0} = the price) or, when another plan ({1}) starts then, <c>MoveAndCharge</c> fills {2} of <c>Body</c>.</summary>
    private sealed record Texts(
        string Subject, string Body, string Charge, string MoveAndCharge, string PerMonth, string PerYear, string VatIncluded, string VatExcluded);

    private static readonly Texts Bg = new(
        "Безплатният Ви пробен период FridgeFork {0} изтича на {1}",
        "Здравейте,\n\nБезплатният Ви пробен период FridgeFork {0} изтича на {1}. {2}\n\nНе искате да продължите? Прекратете абонамента в профила си преди тази дата и няма да бъдете таксувани: {3}\n\nНомер на договора: {4}\n\nFridgeFork",
        "Тогава ще бъдат таксувани {0} и абонаментът ще продължи автоматично.",
        "Тогава започва FridgeFork {1} и ще бъдат таксувани {0}. Абонаментът ще продължи автоматично.",
        "на месец",
        "на година",
        "с ДДС",
        "без ДДС; ДДС се начислява, където е приложимо");

    private static readonly Texts En = new(
        "Your free FridgeFork {0} trial ends on {1}",
        "Hello,\n\nYour free FridgeFork {0} trial ends on {1}. {2}\n\nDon't want to continue? Cancel in your account before that date and nothing will be charged: {3}\n\nContract reference: {4}\n\nFridgeFork",
        "Then {0} will be charged and the subscription continues automatically.",
        "Then FridgeFork {1} starts and {0} will be charged. The subscription continues automatically.",
        "per month",
        "per year",
        "VAT included",
        "excl. VAT; VAT is added where it applies");

    private static readonly Texts Fi = new(
        "Maksuton FridgeFork {0} -kokeilujaksosi päättyy {1}",
        "Hei,\n\nMaksuton FridgeFork {0} -kokeilujaksosi päättyy {1}. {2}\n\nEtkö halua jatkaa? Peruuta tilaus tililläsi ennen tätä päivää, niin mitään ei veloiteta: {3}\n\nSopimusnumero: {4}\n\nFridgeFork",
        "Silloin veloitetaan {0} ja tilaus jatkuu automaattisesti.",
        "Silloin FridgeFork {1} alkaa ja veloitetaan {0}. Tilaus jatkuu automaattisesti.",
        "kuukaudessa",
        "vuodessa",
        "sis. ALV",
        "ei sis. ALV:tä; ALV lisätään, jos sitä sovelletaan");

    /// <summary>
    /// Builds the e-mail. <paramref name="baseUrl"/> is the web app (no trailing slash). <paramref name="amount"/> is the
    /// tier's list price × quantity: gross for Pro / Premium, net for Business (<see cref="BillingPlans.PriceIncludesVat"/>).
    /// <paramref name="tier"/> is the plan that is charged when the trial ends. <paramref name="trialTier"/> is the plan of the
    /// running trial, needed only when it is another one: the subject and the first sentence then name it, and the text says
    /// that <paramref name="tier"/> starts afterwards.
    /// </summary>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        BillingPeriod period,
        DateTime trialEndsAtUtc,
        decimal amount,
        string currency,
        string contractRef,
        TimeZoneInfo timeZone,
        string baseUrl,
        string? cancelUrl = null,
        BillingTier? trialTier = null)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var when = BillingEmailFormat.Local(trialEndsAtUtc, timeZone, culture);
        var account = cancelUrl ?? $"{baseUrl}/{language.ToCode()}/account?tab=plan";
        var per = period == BillingPeriod.Yearly ? t.PerYear : t.PerMonth;
        var vat = BillingPlans.PriceIncludesVat(tier) ? t.VatIncluded : t.VatExcluded;
        var price = $"{BillingEmailFormat.Money(amount, currency, culture)} {per} ({vat})";
        var runningTier = trialTier ?? tier;
        var then = string.Format(CultureInfo.InvariantCulture, runningTier == tier ? t.Charge : t.MoveAndCharge, price, tier);
        return new EmailMessage(
            to,
            string.Format(CultureInfo.InvariantCulture, t.Subject, runningTier, when),
            string.Format(CultureInfo.InvariantCulture, t.Body, runningTier, when, then, account, contractRef),
            HtmlBody: null);
    }
}

/// <summary>
/// A renewal or first charge (also the first charge after a free trial, or a Business kitchen proration) failed (decision E
/// of 2026-12-15, sent once per failed invoice on <c>invoice.payment_failed</c>): the plan, the amount of the open invoice,
/// that the provider retries automatically, the link to pay the open invoice with another card (the provider's hosted
/// invoice page; else the account's Plan page or the Company page), and that the plan ends if the payment cannot be
/// collected. Plain text, bg / en / fi. DRAFT: needs review.
/// </summary>
public static class PaymentFailedEmail
{
    private sealed record Texts(string Subject, string Intro, string PayLink, string AccountLink, string Ends, string Reference);

    private static readonly Texts Bg = new(
        "Плащането за FridgeFork {0} не бе успешно",
        "Здравейте,\n\nПлащането от {1} за плана Ви FridgeFork {0} не можа да бъде събрано. Ще опитаме отново автоматично.",
        "За да запазите плана си, платете неплатената фактура с друга карта тук: {0}",
        "За да запазите плана си, вижте неплатеното плащане в профила си: {0}",
        "Ако плащането не може да бъде събрано, планът ще приключи.",
        "Номер на договора: {0}");

    private static readonly Texts En = new(
        "Your FridgeFork {0} payment failed",
        "Hello,\n\nThe payment of {1} for your FridgeFork {0} plan could not be collected. We will retry it automatically.",
        "To keep your plan, pay the open invoice with another card here: {0}",
        "To keep your plan, see the open payment in your account: {0}",
        "If the payment cannot be collected, the plan ends.",
        "Contract reference: {0}");

    private static readonly Texts Fi = new(
        "FridgeFork {0} -maksusi epäonnistui",
        "Hei,\n\nFridgeFork {0} -tilauksesi maksua ({1}) ei voitu veloittaa. Yritämme veloitusta automaattisesti uudelleen.",
        "Jos haluat pitää tilauksesi, maksa avoin lasku toisella kortilla täällä: {0}",
        "Jos haluat pitää tilauksesi, katso avoin maksu tililläsi: {0}",
        "Jos maksua ei saada veloitettua, tilaus päättyy.",
        "Sopimusnumero: {0}");

    /// <summary>
    /// Builds the e-mail. <paramref name="payUrl"/> is the provider's hosted invoice page, or null: then
    /// <paramref name="accountUrl"/> (the Plan or Company page) is linked instead.
    /// </summary>
    public static EmailMessage Create(
        string to,
        Language language,
        BillingTier tier,
        decimal amount,
        string currency,
        string? payUrl,
        string accountUrl,
        string contractRef)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(accountUrl);
        var t = language switch { Language.En => En, Language.Fi => Fi, _ => Bg };
        var culture = BillingEmailFormat.Culture(language);
        var lines = new[]
        {
            F(t.Intro, tier, BillingEmailFormat.Money(amount, currency, culture)),
            string.Empty,
            payUrl is not null ? F(t.PayLink, payUrl) : F(t.AccountLink, accountUrl),
            string.Empty,
            t.Ends,
            string.Empty,
            F(t.Reference, contractRef),
            string.Empty,
            "FridgeFork",
        };
        return new EmailMessage(to, F(t.Subject, tier), string.Join('\n', lines), HtmlBody: null);
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}

/// <summary>
/// The reminder of a prepaid free trial (D5) that is not paid yet, e-mailed on trial days 4 and 6: the trial end, the yearly
/// amount incl. VAT, the pay link (<see cref="PrepaidPayLinks"/>; the contract confirmation had it already) and that a bank
/// transfer can take a few days. Nothing is charged automatically. Plain text, bg / en / fi.
/// </summary>
public static class PrepaidTrialPaymentEmail
{
    private sealed record Texts(string Subject, string Body);

    private static readonly Texts Bg = new(
        "Безплатният Ви пробен период FridgeFork {0} изтича на {1}",
        "Здравейте,\n\nБезплатният Ви пробен период FridgeFork {0} изтича на {1}. Той не се подновява автоматично и нищо не се таксува без Вашето действие.\n\nЗа да продължите, платете предплатената година ({2} с ДДС) тук; годината започва, когато пробният период изтече: {3}\n\nАко не платите, достъпът Ви приключва на {1}.\n\nБанковият превод може да отнеме няколко дни. Ако вече сте го направили, не обръщайте внимание на този имейл.\n\nНомер на договора: {4}\n\nFridgeFork");

    private static readonly Texts En = new(
        "Your free FridgeFork {0} trial ends on {1}",
        "Hello,\n\nYour free FridgeFork {0} trial ends on {1}. It does not renew automatically and nothing is charged without your action.\n\nTo continue, pay for the prepaid year ({2} incl. VAT) here; the year starts when the trial ends: {3}\n\nIf you do not pay, your access ends on {1}.\n\nA bank transfer can take a few days. If you have already sent one, you can ignore this e-mail.\n\nContract reference: {4}\n\nFridgeFork");

    private static readonly Texts Fi = new(
        "Maksuton FridgeFork {0} -kokeilujaksosi päättyy {1}",
        "Hei,\n\nMaksuton FridgeFork {0} -kokeilujaksosi päättyy {1}. Se ei uusiudu automaattisesti, eikä mitään veloiteta ilman toimenpidettäsi.\n\nJatkaaksesi maksa ennakkoon maksettava vuosi ({2} sis. ALV) täällä; vuosi alkaa, kun kokeilujakso päättyy: {3}\n\nJos et maksa, käyttöoikeutesi päättyy {1}.\n\nTilisiirto voi kestää muutaman päivän. Jos olet jo tehnyt sen, voit jättää tämän viestin huomiotta.\n\nSopimusnumero: {4}\n\nFridgeFork");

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
/// <param name="UnitNet">The price of one kitchen per period, excl. VAT (VAT is added where it applies; reverse charge 0 %).</param>
/// <param name="Currency">ISO 4217.</param>
/// <param name="TrialDays">The free trial in days, or 0 (the organization had a Business trial before).</param>
/// <param name="CheckoutUrl">The signed checkout link.</param>
/// <param name="LinkExpiresAtUtc">When the link stops working.</param>
/// <param name="TimeZone">Whose local time the dates are shown in.</param>
/// <param name="VatNumberKnown">
/// True when FridgeFork has the company's VAT number: the checkout page then does not ask for it, so the e-mail does not either.
/// </param>
public sealed record BusinessOffer(
    string OrganizationName,
    int Kitchens,
    BillingPeriod Period,
    decimal UnitNet,
    string Currency,
    int TrialDays,
    string CheckoutUrl,
    DateTime LinkExpiresAtUtc,
    TimeZoneInfo TimeZone,
    bool VatNumberKnown = false);

/// <summary>
/// The Business checkout link a SuperAdmin sends to an organization's Owner (D3, sales-led): kitchens, the price per
/// kitchen and the total per period, the free trial, the onboarding fee note (invoiced separately, never part of checkout)
/// and the link with its expiry. It asks for the VAT number, and says what it changes, only when FridgeFork does not have it.
/// Plain text, bg / en / fi. DRAFT: needs review.
/// </summary>
public static class BusinessCheckoutEmail
{
    private sealed record Texts(
        string Subject,
        string Intro,
        string IntroVatNumberKnown,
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
        "Здравейте,\n\nПодготвихме абонамента FridgeFork Business за {0}. Завършете поръчката чрез защитената връзка по-долу; там можете да въведете фирмените данни и ДДС номера си. Фирма от ЕС извън Финландия, която въведе там ДДС номера си, не плаща ДДС; без номера се начислява ДДС.",
        "Здравейте,\n\nПодготвихме абонамента FridgeFork Business за {0}. Завършете поръчката чрез защитената връзка по-долу; там можете да въведете фирмените данни.",
        "Кухни: {0}",
        "Цена: {0} на кухня {1}, общо {2} {1} (без ДДС; ДДС се начислява, където е приложимо)",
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
        "Hello,\n\nWe have prepared the FridgeFork Business subscription for {0}. Complete it through the secure link below; there you can enter your company details and VAT number. An EU company outside Finland that enters its VAT number there pays no VAT; without the number, VAT is added.",
        "Hello,\n\nWe have prepared the FridgeFork Business subscription for {0}. Complete it through the secure link below; there you can enter your company details.",
        "Kitchens: {0}",
        "Price: {0} per kitchen {1}, {2} {1} in total (excl. VAT; VAT is added where it applies)",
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
        "Hei,\n\nOlemme valmistelleet FridgeFork Business -tilauksen yritykselle {0}. Viimeistelkää tilaus alla olevan suojatun linkin kautta; siellä voitte antaa yrityksen tiedot ja ALV-tunnuksen. Suomen ulkopuolinen EU-yritys, joka antaa siellä ALV-tunnuksensa, ei maksa arvonlisäveroa; ilman tunnusta arvonlisävero lisätään.",
        "Hei,\n\nOlemme valmistelleet FridgeFork Business -tilauksen yritykselle {0}. Viimeistelkää tilaus alla olevan suojatun linkin kautta; siellä voitte antaa yrityksen tiedot.",
        "Keittiöt: {0}",
        "Hinta: {0} keittiöltä {1}, yhteensä {2} {1} (ei sis. ALV:tä; ALV lisätään, jos sitä sovelletaan)",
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
            F(offer.VatNumberKnown ? t.IntroVatNumberKnown : t.Intro, offer.OrganizationName),
            string.Empty,
            F(t.Kitchens, offer.Kitchens),
            F(t.Price,
                BillingEmailFormat.Money(offer.UnitNet, offer.Currency, culture),
                per,
                BillingEmailFormat.Money(offer.UnitNet * offer.Kitchens, offer.Currency, culture)),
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
