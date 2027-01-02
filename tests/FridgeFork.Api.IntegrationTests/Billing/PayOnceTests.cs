using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A prepaid free trial is paid once: the confirmation carries the pay link at once, paying during the trial keeps it, and a
/// second payment (or one after a withdrawal) is recorded and reported, with no extra access.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class PayOnceTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private const string Duplicate = "billing.duplicate-payment";

    [GeneratedRegex(@"https?://[^/\s]+(?<path>/api/v1/billing/renew\?token=[^\s]+)")]
    private static partial Regex PayLink();

    private List<string> PayLinkMails(string email) => [.. MailTo(email).Where(m => m.Contains("/billing/renew", StringComparison.Ordinal))];

    private async Task RunBillingJobAsync()
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/billing", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });
        await JsonOfAsync(response);
    }

    private async Task<(TestUser User, ApiSession Session, string Path)> PrepaidTrialAsync()
    {
        await StartBillingAsync(new Dictionary<string, string?> { ["Billing:Jobs:Enabled"] = "true" });
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        var mail = PayLinkMails(user.Email).ShouldHaveSingleItem("the confirmation carries the pay link");
        return (user, session, PayLink().Match(mail).Groups["path"].Value);
    }

    /// <summary>Opens the pay link: a fresh checkout of the provider. Returns its id.</summary>
    private async Task<string> OpenPayLinkAsync(string path)
    {
        using var response = await App.SendAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync(Token));
        var location = response.Headers.Location!;
        return System.Web.HttpUtility.ParseQueryString(location.Query)["session_id"].ShouldNotBeNull(location.ToString());
    }

    private Task<List<SubscriptionPayment>> PaymentsAsync() =>
        DbAsync(db => db.SubscriptionPayments.AsNoTracking().OrderBy(p => p.PaidAt).ToListAsync(Token));

    private async Task<string[]> DuplicateReasonsAsync() =>
        [.. (await App.AuditAsync(Duplicate)).Select(a => JsonDocument.Parse(a.DetailsJson!).RootElement.GetProperty("reason").GetString()!)];

    [Fact]
    public async Task ACardTrial_HasNoPayLink()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        await BuyAsync(session.AccessToken, trial: true);

        MailTo(user.Email).ShouldNotBeEmpty();
        PayLinkMails(user.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task AConfirmationResentAfterTheTrial_HasNoDeadPayLink()
    {
        await StartBillingAsync(new Dictionary<string, string?> { ["Billing:Jobs:Enabled"] = "true" });
        var (user, session) = await ConsumerAsync();
        App.Emails.Fail = true;
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        MailTo(user.Email).ShouldBeEmpty();
        App.Emails.Fail = false;
        App.Clock.Advance(TimeSpan.FromDays(8));

        await RunBillingJobAsync();

        // The trial is over and unpaid: either no confirmation any more, or one without the link.
        PayLinkMails(user.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task PayingDuringTheTrial_KeepsTheTrial_StartsTheYearAtItsEnd_AndStopsTheReminders()
    {
        var (user, _, path) = await PrepaidTrialAsync();
        var trialEnd = (await StoredSubscriptionAsync(user.Id)).TrialEndsAt.ShouldNotBeNull();

        await CompleteAsync(await OpenPayLinkAsync(path));

        var row = await StoredSubscriptionAsync(user.Id);
        row.TrialEndsAt.ShouldBe(trialEnd);
        row.CurrentPeriodStart.ShouldBe(trialEnd);
        row.CurrentPeriodEnd.ShouldBe(trialEnd.AddYears(1));
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull().ShouldBe(trialEnd.AddYears(1), TimeSpan.FromSeconds(1));
        (await PaymentsAsync()).ShouldHaveSingleItem().IsInitial.ShouldBeTrue();
        var linksSoFar = PayLinkMails(user.Email).Count;

        foreach (var days in new[] { 4.05, 2.0 }) // trial day 4, then day 6
        {
            App.Clock.Advance(TimeSpan.FromDays(days));
            await RunBillingJobAsync();
        }

        PayLinkMails(user.Email).Count.ShouldBe(linksSoFar, "nothing to remind of");
        (await App.AuditAsync(Duplicate)).ShouldBeEmpty();
    }

    [Fact]
    public async Task APayLinkOpenedButNotPaid_DoesNotStopTheReminders()
    {
        var (user, _, path) = await PrepaidTrialAsync();
        await OpenPayLinkAsync(path);

        App.Clock.Advance(TimeSpan.FromDays(4) + TimeSpan.FromHours(1));
        await RunBillingJobAsync();
        PayLinkMails(user.Email).Count.ShouldBe(2, "day 4");

        App.Clock.Advance(TimeSpan.FromDays(2));
        await RunBillingJobAsync();
        PayLinkMails(user.Email).Count.ShouldBe(3, "day 6");
    }

    [Theory]
    [InlineData(0)] // while the trial still runs
    [InlineData(8)] // after its end
    public async Task ASecondPayment_IsRecordedAndReported_AndGivesNothingMore(int daysLater)
    {
        var (user, _, path) = await PrepaidTrialAsync();
        var first = await OpenPayLinkAsync(path);
        var second = await OpenPayLinkAsync(path);
        await CompleteAsync(first);
        var row = await StoredSubscriptionAsync(user.Id);
        var expires = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();
        App.Clock.Advance(TimeSpan.FromDays(daysLater));

        var events = Fake.Simulate(second, Infrastructure.Payments.FakeCheckoutOutcome.Paid);
        foreach (var delivery in events.Concat(events))
        {
            await ShouldSucceedAsync(delivery);
        }

        var payments = await PaymentsAsync();
        payments.Count.ShouldBe(2);
        payments.Count(p => p.IsInitial).ShouldBe(1);
        var after = await StoredSubscriptionAsync(user.Id);
        after.CurrentPeriodStart.ShouldBe(row.CurrentPeriodStart);
        after.CurrentPeriodEnd.ShouldBe(row.CurrentPeriodEnd);
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(expires);
        (await DuplicateReasonsAsync()).ShouldBe(["year-already-paid"]);
    }

    [Fact]
    public async Task APaymentAfterAWithdrawal_IsRecordedAndReported_AndGivesNoAccess()
    {
        var (user, session, path) = await PrepaidTrialAsync();
        var checkoutId = await OpenPayLinkAsync(path);
        using (var withdraw = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken))
        {
            await JsonOfAsync(withdraw);
        }

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        var events = Fake.Simulate(checkoutId, Infrastructure.Payments.FakeCheckoutOutcome.Paid);
        foreach (var delivery in events.Concat(events))
        {
            await ShouldSucceedAsync(delivery);
        }

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await PaymentsAsync()).Count.ShouldBe(1);
        (await DuplicateReasonsAsync()).ShouldBe(["contract-over"]);
    }

    [Fact]
    public async Task APaymentThatArrivesAfterTheUnpaidTrialLapsed_StillBuysTheYear()
    {
        var (user, _, path) = await PrepaidTrialAsync();
        var checkoutId = await OpenPayLinkAsync(path);
        App.Clock.Advance(TimeSpan.FromDays(9));
        await RunBillingJobAsync();
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);

        await CompleteAsync(checkoutId);

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await App.AuditAsync(Duplicate)).ShouldBeEmpty();
    }
}
