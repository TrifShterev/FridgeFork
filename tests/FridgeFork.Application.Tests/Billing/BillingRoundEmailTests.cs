using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The e-mail texts of the billing fixes in bg, en and fi: the pay link of a prepaid trial and the resume notice.</summary>
public sealed class BillingRoundEmailTests
{
    private const string Web = "https://fridgefork.test";
    private const string PayUrl = "https://api.fridgefork.test/api/v1/billing/renew?token=abc";

    private static readonly DateTime Concluded = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    private static ContractConfirmation Contract(RenewalMode mode, DateTime? trialEnd, string? payUrl) => new(
        "ref-1", BillingTier.Pro, BillingPeriod.Yearly, mode, 49.99m, "EUR", Concluded, Concluded.AddDays(14), true, "I agree.",
        TimeZoneInfo.Utc, TrialEndsAtUtc: trialEnd, TrialPayUrl: payUrl);

    private static string Body(Language language, ContractConfirmation contract) =>
        SubscriptionConfirmationEmail.Create("a@example.test", language, contract, Web).TextBody;

    [Theory]
    [InlineData(Language.En, "You can pay for the year now with this link:", "The paid year starts when the trial ends", "your access ends")]
    [InlineData(Language.Bg, "Можете да платите годината още сега", "Платената година започва", "достъпът Ви приключва")]
    [InlineData(Language.Fi, "Voit maksaa vuoden jo nyt", "Maksettu vuosi alkaa", "käyttöoikeutesi päättyy")]
    public void APrepaidTrialConfirmation_HasThePayLinkOnItsOwnLine(Language language, string offer, string starts, string otherwise)
    {
        var body = Body(language, Contract(RenewalMode.Prepaid, Concluded.AddDays(7), PayUrl));

        body.Split('\n').ShouldContain(PayUrl);
        body.ShouldContain(offer);
        body.ShouldContain(starts);
        body.ShouldContain(otherwise);
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Bg)]
    [InlineData(Language.Fi)]
    public void ACardTrial_OrAPrepaidContractWithNothingToPay_HasNoPayLink(Language language)
    {
        var card = Body(language, Contract(RenewalMode.AutoRenew, Concluded.AddDays(7), PayUrl));
        var paidOrOver = Body(language, Contract(RenewalMode.Prepaid, Concluded.AddDays(7), null));
        var noTrial = Body(language, Contract(RenewalMode.Prepaid, null, null));

        card.ShouldNotContain("/billing/renew");
        paidOrOver.ShouldNotContain("/billing/renew");
        paidOrOver.ShouldBe(noTrial, "without a pay link the prepaid trial lines stay out altogether");
    }

    private static readonly DateTime Next = new(2027, 3, 15, 9, 0, 0, DateTimeKind.Utc);

    private static Application.Abstractions.Email.EmailMessage Resumed(Language language, DateTime? next, bool trial) =>
        SubscriptionResumedEmail.Create("a@example.test", language, BillingTier.Premium, next, trial, "ref-7", TimeZoneInfo.Utc, Web);

    [Theory]
    [InlineData(Language.En, "subscription continues", "The next charge is on", "Nothing is charged before then", "/en/account?tab=plan")]
    [InlineData(Language.Bg, "продължава", "Следващото плащане", "няма да бъдете таксувани", "/bg/account?tab=plan")]
    [InlineData(Language.Fi, "jatkuu", "Seuraava veloitus", "mitään ei veloiteta", "/fi/account?tab=plan")]
    public void TheResumeEmail_NamesThePlanAndTheNextCharge(Language language, string subject, string charge, string trialPromise, string link)
    {
        var paid = Resumed(language, Next, trial: false);
        var trial = Resumed(language, Next, trial: true);
        var unknown = Resumed(language, null, trial: false);

        paid.Subject.ShouldContain(subject);
        paid.TextBody.ShouldContain("Premium");
        paid.TextBody.ShouldContain("ref-7");
        paid.TextBody.ShouldContain(link);
        paid.TextBody.ShouldContain(charge);
        paid.TextBody.ShouldContain("2027");
        paid.TextBody.ShouldNotContain(trialPromise);
        trial.TextBody.ShouldContain(trialPromise);
        trial.TextBody.ShouldContain("2027");
        unknown.TextBody.ShouldNotContain(charge);
        unknown.TextBody.ShouldNotContain("2027");
    }
}
