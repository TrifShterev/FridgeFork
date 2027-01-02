using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The contract confirmation (CRD art. 8(7)) reaches the buyer exactly once.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ConfirmationEmailOnceTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private static readonly Dictionary<string, string?> JobsOn = new() { ["Billing:Jobs:Enabled"] = "true" };

    private Task<DateTime?> ConfirmedAtAsync(Guid userId) =>
        DbAsync(db => db.ImmediateStartConsents.AsNoTracking().Where(c => c.UserId == userId).Select(c => c.ConfirmationSentAt).SingleAsync(Token));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllEventsOfOnePurchase_AtOnce_SendOneConfirmation(bool trial)
    {
        await StartBillingAsync(configureServices: SlowMail);
        var problems = new List<string>();
        for (var round = 0; round < 3; round++)
        {
            var (user, session) = await ConsumerAsync();
            var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew", trial);
            var events = await PurchaseEventsAsync(checkoutId);

            _ = await DeliverTogetherAsync(events);

            var mails = MailTo(user.Email).Count();
            if (mails != 1)
            {
                problems.Add($"round {round}: {mails} confirmation e-mails");
            }
        }

        problems.ShouldBeEmpty(string.Join("\n", problems));
    }

    [Fact]
    public async Task TheSameCheckoutEvent_DeliveredTwiceAtOnce_SendsOneConfirmation()
    {
        await StartBillingAsync(configureServices: SlowMail);
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var completed = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid)
            .Single(d => d.Body.Contains("checkout.session.completed", StringComparison.Ordinal));

        _ = await DeliverTogetherAsync([completed, completed]);

        MailTo(user.Email).Count().ShouldBe(1);
    }

    [Fact]
    public async Task AFailedSend_LeavesTheConsentUnconfirmed_AndTheResendJobSendsExactlyOne()
    {
        await StartBillingAsync(JobsOn);
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        App.Emails.Fail = true;
        foreach (var delivery in Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid))
        {
            await ShouldSucceedAsync(delivery);
        }

        (await ConfirmedAtAsync(user.Id)).ShouldBeNull();
        MailTo(user.Email).ShouldBeEmpty();
        App.Emails.Fail = false;
        App.Clock.Advance(TimeSpan.FromMinutes(21));

        await RunBillingJobAsync();
        await RunBillingJobAsync();

        MailTo(user.Email).Count().ShouldBe(1);
        (await ConfirmedAtAsync(user.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task TwoResendRunsAtOnce_SendOneConfirmation()
    {
        await StartBillingAsync(JobsOn, configureServices: SlowMail);
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        App.Emails.Fail = true;
        foreach (var delivery in Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid))
        {
            await ShouldSucceedAsync(delivery);
        }

        App.Emails.Fail = false;
        App.Clock.Advance(TimeSpan.FromMinutes(21));

        async Task ResendAsync()
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            _ = await scope.ServiceProvider.GetRequiredService<ResendConfirmationsHandler>().HandleAsync(Token);
        }

        await Task.WhenAll(ResendAsync(), ResendAsync());

        MailTo(user.Email).Count().ShouldBe(1);
    }

    private async Task RunBillingJobAsync()
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/billing", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });
        await JsonOfAsync(response);
    }
}
