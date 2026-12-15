using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// Decisions E, K and L of 2026-12-15, the pure parts: the failed-payment e-mail (bg / en / fi, the hosted link or the plan-page
/// fallback), "excl. VAT" for Business and VAT-included for Pro in the trial-ending and Business-offer e-mails, and Stripe's
/// proration behaviour per quantity change.
/// </summary>
public sealed class PaymentFailedAndVatEmailTests
{
    private const string Hosted = "https://pay.example.test/invoice/in_1";
    private const string Account = "https://fridgefork.test/en/account?tab=plan";

    // ---------------------------------------------------------------- the failed-payment e-mail

    [Theory]
    [InlineData(Language.En, "payment failed", "pay the open invoice with another card here", "could not be collected", "the plan ends", "Contract reference")]
    [InlineData(Language.Bg, "не бе успешно", "платете неплатената фактура с друга карта тук", "не можа да бъде събрано", "планът ще приключи", "Номер на договора")]
    [InlineData(Language.Fi, "epäonnistui", "maksa avoin lasku toisella kortilla täällä", "ei voitu veloittaa", "tilaus päättyy", "Sopimusnumero")]
    public void TheFailedPaymentEmail_IsLocalized_AndLinksTheHostedInvoice(Language language, string subject, string payLink, string intro, string ends, string reference)
    {
        var mail = PaymentFailedEmail.Create("a@example.test", language, BillingTier.Pro, 49.99m, "EUR", Hosted, Account, "ref-1");

        mail.To.ShouldBe("a@example.test");
        mail.Subject.ShouldContain(subject);
        mail.Subject.ShouldContain("Pro");
        mail.TextBody.ShouldContain(payLink);
        mail.TextBody.ShouldContain(intro);
        mail.TextBody.ShouldContain(ends);
        mail.TextBody.ShouldContain(reference + ": ref-1");
        mail.TextBody.ShouldContain(Hosted);
        mail.TextBody.ShouldContain("49", Case.Insensitive, "the amount of the open invoice");
        mail.TextBody.ShouldNotContain(Account, Case.Sensitive, "the hosted page replaces the plan-page link");
        mail.HtmlBody.ShouldBeNull();
    }

    [Theory]
    [InlineData(Language.En, "see the open payment in your account")]
    [InlineData(Language.Bg, "вижте неплатеното плащане в профила си")]
    [InlineData(Language.Fi, "katso avoin maksu tililläsi")]
    public void WithoutAHostedUrl_TheEmailLinksThePlanPage(Language language, string fallback)
    {
        var mail = PaymentFailedEmail.Create("a@example.test", language, BillingTier.Premium, 8.99m, "EUR", null, Account, "ref-2");

        mail.TextBody.ShouldContain(fallback);
        mail.TextBody.ShouldContain(Account);
        mail.TextBody.ShouldNotContain("pay.example.test");
    }

    [Fact]
    public void ForBusiness_TheEmailNamesTheTier_AndLinksTheCompanyPage()
    {
        const string company = "https://fridgefork.test/en/company";

        var mail = PaymentFailedEmail.Create("owner@example.test", Language.En, BillingTier.Business, 356.96m, "EUR", null, company, "ref-3");

        mail.Subject.ShouldContain("Business");
        mail.TextBody.ShouldContain(company);
    }

    // ---------------------------------------------------------------- excl. VAT for Business

    private static readonly DateTime TrialEnd = new(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(Language.En, "excl. VAT", "VAT included")]
    [InlineData(Language.Bg, "без ДДС", "с ДДС")]
    [InlineData(Language.Fi, "ei sis. ALV", "sis. ALV")]
    public void TheTrialEndingEmail_SaysExclVatForBusiness_AndVatIncludedForPro(Language language, string excluded, string included)
    {
        var business = TrialEndingEmail.Create("a@example.test", language, BillingTier.Business, BillingPeriod.Monthly, TrialEnd, 299.97m, "EUR", "ref", TimeZoneInfo.Utc, "https://fridgefork.test");
        var pro = TrialEndingEmail.Create("a@example.test", language, BillingTier.Pro, BillingPeriod.Yearly, TrialEnd, 49.99m, "EUR", "ref", TimeZoneInfo.Utc, "https://fridgefork.test");

        business.TextBody.ShouldContain(excluded);
        business.TextBody.ShouldNotContain("(" + included + ")");
        pro.TextBody.ShouldContain("(" + included + ")");
        pro.TextBody.ShouldNotContain("excl. VAT");
    }

    [Theory]
    [InlineData(Language.En, "excl. VAT; VAT is added where it applies")]
    [InlineData(Language.Bg, "без ДДС; ДДС се начислява, където е приложимо")]
    [InlineData(Language.Fi, "ei sis. ALV:tä; ALV lisätään, jos sitä sovelletaan")]
    public void TheBusinessOfferEmail_SaysThePriceIsExclVat(Language language, string expected)
    {
        var offer = new BusinessOffer("Acme", 3, BillingPeriod.Monthly, 99.99m, "EUR", 7, "https://fridgefork.test/api/v1/billing/business-checkout?token=t", TrialEnd, TimeZoneInfo.Utc);

        var mail = BusinessCheckoutEmail.Create("owner@example.test", language, offer);

        mail.TextBody.ShouldContain(expected);
        mail.TextBody.ShouldContain("299", Case.Insensitive, "the total of 3 kitchens, net");
    }

    [Theory]
    [InlineData(BillingTier.Pro, true)]
    [InlineData(BillingTier.Premium, true)]
    [InlineData(BillingTier.Business, false)]
    public void OnlyBusinessIsListedExcludingVat(BillingTier tier, bool includesVat) =>
        BillingPlans.PriceIncludesVat(tier).ShouldBe(includesVat);

    // ---------------------------------------------------------------- the proration (decision K)

    [Theory]
    [InlineData(3, 5, "always_invoice")]
    [InlineData(1, 2, "always_invoice")]
    [InlineData(5, 2, "create_prorations")]
    [InlineData(2, 1, "create_prorations")]
    [InlineData(3, 3, "create_prorations")]
    public void MoreKitchensAreInvoicedAtOnce_FewerAreACreditOnTheNextInvoice(long from, long to, string expected) =>
        StripePaymentGateway.ProrationBehaviorFor(from, to).ShouldBe(expected);
}
