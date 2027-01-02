using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The e-mail after a deletion stopped a renewing plan: bg, en and fi, with and without the withdrawal sentence.</summary>
public sealed class AccountDeletedPlanEmailTests
{
    [Theory]
    [InlineData(Language.En, "will not renew", "will not be charged again", "withdraw from the contract until", "Contract reference", "en")]
    [InlineData(Language.Bg, "няма да се поднови", "няма да бъдете таксувани", "да се откажете от договора до", "Номер на договора", "bg")]
    [InlineData(Language.Fi, "ei uusiudu", "veloiteta enää mitään", "peruuttaa sopimuksen", "Sopimusnumero", "fi")]
    public void TheEmail_IsLocalized_AndOffersWithdrawalOnlyWithADeadline(
        Language language, string subject, string noCharge, string withdraw, string reference, string path)
    {
        var deadline = new DateTime(2027, 3, 14, 12, 0, 0, DateTimeKind.Utc);
        var link = $"https://fridgefork.test/{path}/withdraw";

        var with = AccountDeletedPlanEmail.Create(
            "a@example.test", language, BillingTier.Premium, deadline, "ref-1", TimeZoneInfo.Utc, "https://fridgefork.test");
        var without = AccountDeletedPlanEmail.Create(
            "a@example.test", language, BillingTier.Premium, null, "ref-1", TimeZoneInfo.Utc, "https://fridgefork.test");

        with.To.ShouldBe("a@example.test");
        foreach (var mail in new[] { with, without })
        {
            mail.Subject.ShouldContain(subject);
            mail.TextBody.ShouldContain(noCharge);
            mail.TextBody.ShouldContain("Premium");
            mail.TextBody.ShouldContain(reference + ": ref-1");
            mail.HtmlBody.ShouldBeNull();
        }

        with.TextBody.ShouldContain(withdraw);
        with.TextBody.ShouldContain(link);
        with.TextBody.ShouldContain("2027");
        without.TextBody.ShouldNotContain(withdraw);
        without.TextBody.ShouldNotContain(link);
        without.TextBody.ShouldNotContain("2027");
    }
}
