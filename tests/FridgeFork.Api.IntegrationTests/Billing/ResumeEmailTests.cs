using FridgeFork.Api.IntegrationTests.Database;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Resuming a cancelled subscription is confirmed by e-mail, once.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ResumeEmailTests(SqlServerFixture database) : BillingTestBase(database)
{
    private async Task PostOkAsync(string path, string bearer, string language)
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, path, new { }, bearer, headers: new Dictionary<string, string> { ["Accept-Language"] = language });
        await JsonOfAsync(response);
    }

    [Theory]
    [InlineData("en", "subscription continues", "The next charge is on", false)]
    [InlineData("bg", "продължава", "Следващото плащане", false)]
    [InlineData("fi", "tilauksesi jatkuu", "Seuraava veloitus", false)]
    [InlineData("en", "subscription continues", "Nothing is charged before then", true)]
    public async Task ARealResume_SendsOneEmail_AndARepeatSendsNone(string language, string subject, string sentence, bool trial)
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, trial: trial);
        await PostOkAsync("/api/v1/me/subscription/cancel", session.AccessToken, language);
        var before = MailTo(user.Email).Count();

        await PostOkAsync("/api/v1/me/subscription/resume", session.AccessToken, language);

        var mails = MailTo(user.Email).Skip(before).ToList();
        var mail = mails.ShouldHaveSingleItem();
        mail.ShouldContain(subject);
        mail.ShouldContain("Pro");
        mail.ShouldContain(sentence);

        using var again = await App.PostAsync("/api/v1/me/subscription/resume", new { }, session.AccessToken);
        MailTo(user.Email).Count().ShouldBe(before + 1);
    }
}
