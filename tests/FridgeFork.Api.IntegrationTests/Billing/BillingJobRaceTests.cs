using System.Net;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A billing job step with another writer between its list of rows and its save (races 8 to 10 of the billing-row-races
/// round): what the other writer did must stay. A webhook can only change a row of a prepaid trial (race 10, the payment
/// through the pay link). For a year that waits for its start (8) the other writer is a withdrawal, and for a finished year
/// (9) a direct database change, because no webhook changes such rows.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class BillingJobRaceTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private readonly Interleave _hook = new();

    [GeneratedRegex(@"https?://[^/\s]+(?<path>/api/v1/billing/renew\?token=[^\s]+)")]
    private static partial Regex PayLink();

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    private Task StartRaceAsync() => StartBillingAsync(
        new Dictionary<string, string?> { ["Billing:Jobs:Enabled"] = "true" }, configureServices: Interleave.Wire(_hook));

    private async Task<BillingJobResult> RunAsync<T>(Func<T, CancellationToken, Task<BillingJobResult>> run)
        where T : notnull
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<T>(), Token);
    }

    [Theory]
    [InlineData(nameof(IBillingStore.ListPrepaidDueToStartAsync))]
    [InlineData(nameof(IBillingStore.FindInitialPaymentAsync))]
    public async Task R08_StartingADueYear_ThatIsWithdrawnInTheMiddle_LeavesItWithdrawn(string after)
    {
        await StartRaceAsync();
        var (user, session) = await ConsumerAsync();
        var id = await PrepaidSeed.AddYearAsync(Database, user.Id, BillingTier.Pro, SubscriptionStatus.PendingStart, Now.AddMinutes(-1));
        var concluded = Now.AddDays(-1);
        var deadline = concluded.AddDays(14);
        // Like a bought year: it has a provider customer (the lock key) and its withdrawal period still runs.
        await DbAsync(db => db.Subscriptions.Where(s => s.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.ContractConcludedAt, concluded).SetProperty(x => x.WithdrawalDeadline, deadline)
                .SetProperty(x => x.ProviderCustomerId, "cus_seed_" + id.ToString("N")), Token));
        _hook.During(after, async () =>
        {
            using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
            _ = await JsonOfAsync(response);
        });

        var result = await RunAsync<StartDuePrepaidHandler>((h, ct) => h.HandleAsync(ct));
        await _hook.FinishAsync();

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn, "the job must not overwrite the withdrawal");
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("no plan for a withdrawn contract");
        result.Failed.ShouldBe(0);
    }

    [Theory]
    [InlineData("withdrawn")]
    [InlineData("extended")]
    public async Task R09_EndingAFinishedYear_ThatChangesInTheMiddle_KeepsTheChange(string change)
    {
        await StartRaceAsync();
        var (user, _) = await ConsumerAsync();
        var id = await PrepaidSeed.AddYearAsync(Database, user.Id, BillingTier.Pro, SubscriptionStatus.Active, Now.AddYears(-1).AddDays(-1));
        var newEnd = new DateTime(Now.Year + 1, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        _hook.After(nameof(IBillingStore.ListPrepaidEndingAsync), async () =>
        {
            var changed = await DbAsync(db =>
            {
                var year = db.Subscriptions.Where(s => s.Id == id);
                return change == "withdrawn"
                    ? year.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SubscriptionStatus.Withdrawn), Token)
                    : year.ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentPeriodEnd, newEnd), Token);
            });
            changed.ShouldBe(1);
        });

        var result = await RunAsync<EndExpiredPrepaidHandler>((h, ct) => h.HandleAsync(ct));
        await _hook.FinishAsync();

        var stored = await StoredSubscriptionAsync(user.Id);
        if (change == "withdrawn")
        {
            stored.Status.ShouldBe(SubscriptionStatus.Withdrawn, "the change made after the list must not be overwritten");
        }
        else
        {
            stored.CurrentPeriodEnd!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the change made after the list must not be overwritten");
            stored.Status.ShouldBe(SubscriptionStatus.Active, "the year is not over any more");
        }

        result.Failed.ShouldBe(0);
    }

    [Fact]
    public async Task R10_EndingAnUnpaidTrial_WhileItsPayLinkIsPaid_LeavesThePaidYear()
    {
        await StartRaceAsync();
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        var mail = MailTo(user.Email).Single(m => m.Contains("/billing/renew", StringComparison.Ordinal));
        using var open = await App.SendAsync(HttpMethod.Get, PayLink().Match(mail).Groups["path"].Value);
        open.StatusCode.ShouldBe(HttpStatusCode.Redirect, await open.Content.ReadAsStringAsync(Token));
        var payPage = System.Web.HttpUtility.ParseQueryString(open.Headers.Location!.Query)["session_id"]!;
        App.Clock.Advance(TimeSpan.FromDays(8));
        var payment = Fake.Simulate(payPage, FakeCheckoutOutcome.Paid).ToArray();
        _hook.DeliverDuring(nameof(IBillingStore.HasPaymentsAsync), DeliverAsync, payment);

        var result = await RunAsync<EndExpiredPrepaidTrialsHandler>((h, ct) => h.HandleAsync(ct));
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.Active, "the year is paid: the job must not overwrite it as Ended");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the plan of the paid year");
        result.Failed.ShouldBe(0);
    }
}
