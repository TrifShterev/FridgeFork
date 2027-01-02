using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A subscription row without a provider customer (a prepaid trial): it has a lock of its own. Test 6 puts the payment webhook
/// of an older pay page (the customer is not on the row, as before this release) in the middle of the locked part of an action;
/// test 7 holds the row lock longer than the API waits for it.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class RowLockRaceTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private readonly Interleave _hook = new();

    [GeneratedRegex(@"https?://[^/\s]+(?<path>/api/v1/billing/renew\?token=[^\s]+)")]
    private static partial Regex PayLink();

    private Task StartRaceAsync() => StartBillingAsync(
        new Dictionary<string, string?> { ["Billing:Jobs:Enabled"] = "true" }, configureServices: Interleave.Wire(_hook));

    private sealed record Trial(TestUser User, ApiSession Session, string PayPage, string PayLinkPath);

    /// <summary>A prepaid trial whose pay page is open while its row names no customer.</summary>
    private async Task<Trial> TrialWithAnOldPayPageAsync()
    {
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        var mail = MailTo(user.Email).Single(m => m.Contains("/billing/renew", StringComparison.Ordinal));
        var path = PayLink().Match(mail).Groups["path"].Value;
        using var open = await App.SendAsync(HttpMethod.Get, path);
        open.StatusCode.ShouldBe(HttpStatusCode.Redirect, await open.Content.ReadAsStringAsync(Token));
        var payPage = System.Web.HttpUtility.ParseQueryString(open.Headers.Location!.Query)["session_id"]!;
        await ForgetCustomerAsync(user.Id);
        return new Trial(user, session, payPage, path);
    }

    private async Task ForgetCustomerAsync(Guid userId) =>
        (await DbAsync(db => db.Subscriptions.Where(s => s.UserId == userId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.ProviderCustomerId, (string?)null), Token))).ShouldBe(1);

    private async Task ShouldBeThePaidYearAsync(Trial trial)
    {
        var row = await StoredSubscriptionAsync(trial.User.Id);
        row.Status.ShouldBe(SubscriptionStatus.Active, "the year is paid: the action must not overwrite it");
        row.ProviderCustomerId.ShouldNotBeNull("the customer the webhook stored");
        (await HasPaidRoleAsync(trial.User.Id)).ShouldBeTrue("the plan of the paid year");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == row.Id, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task T06a_EndingAnUnpaidTrial_WhileTheOldPayPageIsPaid_LeavesThePaidYear()
    {
        await StartRaceAsync();
        var trial = await TrialWithAnOldPayPageAsync();
        App.Clock.Advance(TimeSpan.FromDays(8));
        var payment = Fake.Simulate(trial.PayPage, FakeCheckoutOutcome.Paid).ToArray();
        _hook.DeliverDuring(nameof(IBillingStore.HasPaymentsAsync), DeliverAsync, payment);

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<EndExpiredPrepaidTrialsHandler>().HandleAsync(Token);
        await _hook.FinishAsync();

        await ShouldBeThePaidYearAsync(trial);
        result.Failed.ShouldBe(0);
    }

    [Fact]
    public async Task T06b_CheckoutCleanUpOfALapsedTrial_WhileTheOldPayPageIsPaid_LeavesThePaidYear()
    {
        await StartRaceAsync();
        var trial = await TrialWithAnOldPayPageAsync();
        App.Clock.Advance(TimeSpan.FromDays(8)); // the trial is over, the billing job has not run
        var payment = Fake.Simulate(trial.PayPage, FakeCheckoutOutcome.Paid).ToArray();
        // The first read of the payment decides to end the trial; the second one is the same decision under the lock.
        _hook.After(nameof(IBillingStore.FindInitialPaymentAsync), () =>
        {
            _hook.DeliverDuring(nameof(IBillingStore.FindInitialPaymentAsync), DeliverAsync, payment);
            return Task.CompletedTask;
        });

        using var response = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, trial.Session.AccessToken);
        var answer = await response.Content.ReadAsStringAsync(Token);
        await _hook.FinishAsync();

        await ShouldBeThePaidYearAsync(trial);
        // The webhook waits for the row lock: the checkout can be through before the year is stored (200) or see it (409).
        response.StatusCode.ShouldBeOneOf([HttpStatusCode.OK, HttpStatusCode.Conflict], answer);
    }

    [Fact]
    public async Task T06c_Withdrawal_WhileTheOldPayPageIsPaidAfterItsReRead_StaysWithdrawn_AndThePaymentIsRecorded()
    {
        await StartRaceAsync();
        var trial = await TrialWithAnOldPayPageAsync();
        var payment = Fake.Simulate(trial.PayPage, FakeCheckoutOutcome.Paid).ToArray();
        // The notice is stored first; the next read of the row is the one the withdrawal saves from.
        _hook.After(nameof(IBillingStore.AddWithdrawalAsync), () =>
        {
            _hook.DeliverDuring(nameof(IBillingStore.GetSubscriptionAsync), DeliverAsync, payment);
            return Task.CompletedTask;
        });

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, trial.Session.AccessToken);
        var receipt = await JsonOfAsync(response);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(trial.User.Id);
        row.Status.ShouldBe(SubscriptionStatus.Withdrawn, "the withdrawal stays: " + receipt);
        row.ProviderCustomerId.ShouldNotBeNull("the customer the webhook stored must not be overwritten");
        (await HasPaidRoleAsync(trial.User.Id)).ShouldBeFalse("no plan after the withdrawal");
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().ToListAsync(Token))).ShouldHaveSingleItem("the payment is recorded");
        // The webhook waits for the row lock, so its payment can come after the withdrawal has looked for one again. Then
        // it is a payment after the end: recorded and reported to the admins. In either order it must not go unnoticed.
        var refunds = await RefundsAsync(row.Id);
        if (refunds.Count == 0)
        {
            (await App.AuditAsync(AuditActions.BillingDuplicatePayment)).Count.ShouldBe(1, "the admins are told about the money");
        }
        else
        {
            refunds.ShouldHaveSingleItem().Amount.ShouldBe(paid.AmountGross);
        }
    }

    [Fact]
    public async Task AJobThatSawNoCustomer_WhileTheWebhookStoresItMeanwhile_WorksOnTheFreshRow()
    {
        await StartRaceAsync();
        var trial = await TrialWithAnOldPayPageAsync();
        App.Clock.Advance(TimeSpan.FromDays(8));
        var payment = Fake.Simulate(trial.PayPage, FakeCheckoutOutcome.Paid).ToArray();
        _hook.DeliverDuring(nameof(IBillingStore.ListPrepaidTrialsAsync), DeliverAsync, payment);

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<EndExpiredPrepaidTrialsHandler>().HandleAsync(Token);
        await _hook.FinishAsync();

        await ShouldBeThePaidYearAsync(trial);
        result.ShouldBe(new BillingJobResult(0, 0));
    }

    [Fact]
    public async Task AWithdrawalThatSawNoCustomer_WhileTheWebhookStoresItMeanwhile_WorksOnTheFreshRow()
    {
        await StartRaceAsync();
        var trial = await TrialWithAnOldPayPageAsync();
        var payment = Fake.Simulate(trial.PayPage, FakeCheckoutOutcome.Paid).ToArray();
        _hook.DeliverDuring(nameof(IBillingStore.AddWithdrawalAsync), DeliverAsync, payment);

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, trial.Session.AccessToken);
        _ = await JsonOfAsync(response);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(trial.User.Id);
        row.Status.ShouldBe(SubscriptionStatus.Withdrawn);
        row.ProviderCustomerId.ShouldNotBeNull();
        (await HasPaidRoleAsync(trial.User.Id)).ShouldBeFalse();
        (await RefundsAsync(row.Id)).ShouldHaveSingleItem();
    }

    // ---------------------------------------------------------------- 7: the row lock stays taken

    /// <summary>Takes the application lock and keeps it until the returned action is awaited.</summary>
    private async Task<Func<Task>> HoldRowAsync(Guid userId)
    {
        var id = (await StoredSubscriptionAsync(userId)).Id;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = App.Factory.Services.CreateAsyncScope();
        var holding = scope.ServiceProvider.GetRequiredService<IBillingStore>().RunExclusiveAsync(
            $"subscription:{id:N}",
            TimeSpan.FromSeconds(5),
            async _ =>
            {
                entered.SetResult();
                await release.Task;
                return 0;
            },
            Token);
        await await Task.WhenAny(entered.Task, holding);
        return async () =>
        {
            release.SetResult();
            await holding;
            await scope.DisposeAsync();
        };
    }

    [Fact]
    public async Task T07_WhileTheRowLockStaysTaken_AnActionIs503_AndThePayLinkSaysUnavailable_AndBothWorkAfterwards()
    {
        await StartBillingAsync();
        var (withdrawing, withdrawingSession) = await ConsumerAsync();
        await StartCheckoutAsync(withdrawingSession.AccessToken, "proYearly", "prepaid", trial: true);
        var (paying, payingSession) = await ConsumerAsync();
        await StartCheckoutAsync(payingSession.AccessToken, "proYearly", "prepaid", trial: true);
        var link = PayLink().Match(MailTo(paying.Email).Single(m => m.Contains("/billing/renew", StringComparison.Ordinal))).Groups["path"].Value;
        (await StoredSubscriptionAsync(withdrawing.Id)).ProviderCustomerId.ShouldBeNull("set up: no customer");
        var releaseFirst = await HoldRowAsync(withdrawing.Id);
        var releaseSecond = await HoldRowAsync(paying.Id);

        try
        {
            var withdraw = App.PostAsync(Withdraw, new { confirm = true }, withdrawingSession.AccessToken);
            var open = App.SendAsync(HttpMethod.Get, link);
            using var withdrawn = await withdraw;
            using var opened = await open;

            await withdrawn.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "billing-busy");
            withdrawn.Headers.RetryAfter.ShouldNotBeNull();
            (await StoredSubscriptionAsync(withdrawing.Id)).Status.ShouldBe(SubscriptionStatus.Trialing, "nothing changed");
            opened.StatusCode.ShouldBe(HttpStatusCode.Redirect, await opened.Content.ReadAsStringAsync(Token));
            opened.Headers.Location!.ToString().ShouldContain("renew=unavailable");
            (await StoredSubscriptionAsync(paying.Id)).ProviderCustomerId.ShouldBeNull("nothing changed");
            (await DbAsync(db => db.ImmediateStartConsents.CountAsync(c => c.UserId == paying.Id, Token))).ShouldBe(1, "no pay page was made");
        }
        finally
        {
            await releaseFirst();
            await releaseSecond();
        }

        using var again = await App.PostAsync(Withdraw, new { confirm = true }, withdrawingSession.AccessToken);
        _ = await JsonOfAsync(again);
        (await StoredSubscriptionAsync(withdrawing.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        using var reopened = await App.SendAsync(HttpMethod.Get, link);
        reopened.Headers.Location!.ToString().ShouldContain("session_id=");
        (await StoredSubscriptionAsync(paying.Id)).ProviderCustomerId.ShouldNotBeNull();
    }
}
