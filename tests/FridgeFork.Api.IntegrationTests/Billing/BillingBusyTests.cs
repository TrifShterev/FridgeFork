using System.Net;
using System.Text.Json;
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
/// The customer lock is not granted (the store throws <see cref="BillingBusyException"/>): what each action answers and what is
/// left for the provider's event or for the next try. Also the subscription that is over by the time the action saves, and the
/// jobs with one row that cannot be done.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BillingBusyTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private static readonly string[] CancellationSubjects = ["Your FridgeFork subscription is cancelled", "Абонаментът Ви за FridgeFork е прекратен", "FridgeFork-tilauksesi on peruutettu"];
    private static readonly string[] ResumedSubjects = ["Your FridgeFork subscription continues", "Абонаментът Ви за FridgeFork продължава", "FridgeFork-tilauksesi jatkuu"];

    private readonly Fault _fault = new();
    private readonly Interleave _hook = new();

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    private Task StartFaultsAsync() => StartBillingAsync(
        new Dictionary<string, string?> { ["Billing:Jobs:Enabled"] = "true" }, configureServices: BillingFaults.Wire(_fault, _hook));

    private void ArmBusy() => _fault.Arm(nameof(IBillingStore.RunExclusiveAsync), () => new BillingBusyException());

    private int MailsWith(string email, string[] subjects) =>
        App.Emails.Sent.Count(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && subjects.Contains(m.Subject));

    private async Task DeliverUpdatedAsync(Subscription row) =>
        await ShouldSucceedAsync(Fake.CreateDelivery("evt_test_" + Guid.NewGuid().ToString("N"), "customer.subscription.updated", row.ProviderSubscriptionId));

    [Theory]
    [InlineData("cancel")]
    [InlineData("resume")]
    [InlineData("planFree")]
    [InlineData("planPro")]
    public async Task AChangeTheProviderAccepted_WhileTheLockIsBusy_AnswersNormally_AndTheEventWritesTheRow(string action)
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, action == "planPro" ? "premiumMonthly" : "proMonthly");
        if (action == "resume")
        {
            using var cancel = await App.PostAsync("/api/v1/me/subscription/cancel", new { }, session.AccessToken);
            await JsonOfAsync(cancel);
        }

        var bearer = await RefreshedTokenAsync(session);
        var before = await StoredSubscriptionAsync(user.Id);
        var cancellations = MailsWith(user.Email, CancellationSubjects);
        var resumes = MailsWith(user.Email, ResumedSubjects);
        ArmBusy();

        if (action is "cancel" or "resume")
        {
            using var response = await App.PostAsync($"/api/v1/me/subscription/{action}", new { }, bearer);
            (await JsonOfAsync(response)).GetProperty("status").GetString().ShouldBe(action == "cancel" ? "cancelAtPeriodEnd" : "active");
        }
        else
        {
            using var response = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = action == "planFree" ? "free" : "pro" }, bearer);
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        }

        _fault.Fired.ShouldBeGreaterThan(0, "the lock was asked for");
        _fault.Disarm();
        var unsaved = await StoredSubscriptionAsync(user.Id);
        unsaved.Status.ShouldBe(before.Status, "left to the provider's event");
        unsaved.Tier.ShouldBe(before.Tier);
        MailsWith(user.Email, CancellationSubjects).ShouldBe(cancellations + (action is "cancel" or "planFree" ? 1 : 0));
        MailsWith(user.Email, ResumedSubjects).ShouldBe(resumes + (action == "resume" ? 1 : 0));
        var audit = action switch
        {
            "cancel" => "billing.subscription-canceled",
            "resume" => "billing.subscription-resumed",
            _ => "billing.plan-change-scheduled",
        };
        (await App.AuditAsync(audit)).Count.ShouldBe(1);

        await DeliverUpdatedAsync(before);

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Status.ShouldBe(action is "cancel" or "planFree" ? SubscriptionStatus.CancelAtPeriodEnd : SubscriptionStatus.Active);
        stored.Tier.ShouldBe(BillingTier.Pro);
        MailsWith(user.Email, CancellationSubjects).ShouldBe(cancellations + (action is "cancel" or "planFree" ? 1 : 0), "the event sends no second one");
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("resume")]
    public async Task ASubscriptionThatIsOverByThen_IsNotBroughtBack_AndGetsNoEmailAndNoAuditRow(string action)
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "proMonthly");
        if (action == "resume")
        {
            using var cancel = await App.PostAsync("/api/v1/me/subscription/cancel", new { }, session.AccessToken);
            await JsonOfAsync(cancel);
        }

        var cancellations = MailsWith(user.Email, CancellationSubjects);
        var audits = (await App.AuditAsync("billing.subscription-canceled")).Count;
        var member = action == "cancel" ? nameof(IPaymentGateway.CancelAtPeriodEndAsync) : nameof(IPaymentGateway.ResumeAsync);
        _hook.During(member, async () =>
        {
            foreach (var delivery in Fake.Simulate(checkoutId, FakeCheckoutOutcome.End))
            {
                await ShouldSucceedAsync(delivery);
            }
        });

        using var response = await App.PostAsync($"/api/v1/me/subscription/{action}", new { }, session.AccessToken);
        (await JsonOfAsync(response)).GetProperty("status").GetString().ShouldBe("ended");
        await _hook.FinishAsync();

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        MailsWith(user.Email, CancellationSubjects).ShouldBe(cancellations);
        MailsWith(user.Email, ResumedSubjects).ShouldBe(0);
        (await App.AuditAsync("billing.subscription-canceled")).Count.ShouldBe(audits);
        (await App.AuditAsync("billing.subscription-resumed")).ShouldBeEmpty();
    }

    private static string RefundsUrl(Guid userId) => $"/api/v1/admin/users/{userId}/refunds";

    private async Task<(TestUser User, ApiSession Admin, SubscriptionPayment Payment)> PaidSubscriberAsync()
    {
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var admin = await AdminAsync();
        return (user, admin, await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token)));
    }

    private async Task<int> ProviderRefundsAsync(SubscriptionPayment payment) =>
        (await Fake.ListRefundsAsync(payment.ProviderPaymentRef!, Token)).Count;

    [Fact]
    public async Task ARefundThatEndsAccess_WhileTheLockIsBusy_Is503_WithNothingDone_AndTheRepeatRefundsOnce()
    {
        await StartFaultsAsync();
        var (user, admin, payment) = await PaidSubscriberAsync();
        var body = new { paymentId = payment.Id, kind = "goodwill", reason = "Goodwill.", endAccess = true };
        ArmBusy();

        using var busy = await App.PostAsync(RefundsUrl(user.Id), body, admin.AccessToken);

        (await busy.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "billing-busy")).GetProperty("code").GetString().ShouldBe("billing-busy");
        busy.Headers.RetryAfter.ShouldNotBeNull();
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(0);
        (await ProviderRefundsAsync(payment)).ShouldBe(0);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();

        _fault.Disarm();
        using var again = await App.PostAsync(RefundsUrl(user.Id), body, admin.AccessToken);

        again.StatusCode.ShouldBe(HttpStatusCode.Created, await again.Content.ReadAsStringAsync(Token));
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(1);
        (await ProviderRefundsAsync(payment)).ShouldBe(1);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task ARefundThatKeepsAccess_TakesNoLock()
    {
        await StartFaultsAsync();
        var (user, admin, payment) = await PaidSubscriberAsync();
        ArmBusy();

        using var response = await App.PostAsync(
            RefundsUrl(user.Id), new { paymentId = payment.Id, kind = "goodwill", amount = 5m, reason = "Goodwill." }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        _fault.Fired.ShouldBe(0);
    }

    [Fact]
    public async Task AWithdrawal_WhileTheLockIsBusy_Is503_StaysReceived_AndTheNextTryFinishesWithOneRefund()
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var payment = await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token));
        ArmBusy();

        using var busy = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        await busy.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "billing-busy");
        (await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token))).Status.ShouldBe(WithdrawalStatus.Received);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await ProviderRefundsAsync(payment)).ShouldBe(1);

        _fault.Disarm();
        using var again = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        (await JsonOfAsync(again)).GetProperty("status").GetString().ShouldBe("refunded");
        (await ProviderRefundsAsync(payment)).ShouldBe(1, "one refund");
        (await RefundsAsync(payment.SubscriptionId)).ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("?lang=en", null, "Another change to this subscription is still being saved. Please wait a moment and try again.")]
    [InlineData("?lang=bg", null, "Друга промяна по този абонамент все още се записва. Моля, изчакайте малко и опитайте отново.")]
    [InlineData("?lang=fi", null, "Toinen muutos tähän tilaukseen on vielä tallentumassa. Odota hetki ja yritä uudelleen.")]
    [InlineData("", "fi", "Toinen muutos tähän tilaukseen on vielä tallentumassa. Odota hetki ja yritä uudelleen.")]
    [InlineData("", "bg", "Друга промяна по този абонамент все още се записва. Моля, изчакайте малко и опитайте отново.")]
    public async Task ABusyWebhookDelivery_Is503_SoThatTheProviderRepeatsIt_WithATitleInTheAskedLanguage(string query, string? accept, string title)
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        var delivery = Fake.CreateDelivery("evt_busy", "customer.subscription.updated", (await StoredSubscriptionAsync(user.Id)).ProviderSubscriptionId);
        ArmBusy();
        using var request = new HttpRequestMessage(HttpMethod.Post, Webhook + query) { Content = new StringContent(delivery.Body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Stripe-Signature", delivery.Signature);
        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", accept);
        }

        using var response = await App.Client.SendAsync(request, Token);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "billing-busy");
        problem.GetProperty("title").GetString().ShouldBe(title);
        response.Headers.RetryAfter.ShouldNotBeNull();

        _fault.Disarm();
        await ShouldSucceedAsync(delivery);
    }

    /// <summary>A prepaid row that is due for the job, with a customer (so that the job takes a lock).</summary>
    private async Task<Guid> DueRowAsync(string job)
    {
        var (user, _) = await ConsumerAsync();
        var (status, start) = job switch
        {
            "start" => (SubscriptionStatus.PendingStart, Now.AddMinutes(-1)),
            "end" => (SubscriptionStatus.Active, Now.AddYears(-1).AddDays(-1)),
            _ => (SubscriptionStatus.Trialing, Now.AddDays(-8)),
        };
        var id = await PrepaidSeed.AddYearAsync(Database, user.Id, BillingTier.Pro, status, start, paid: job != "trial");
        var trialEnd = job == "trial" ? Now.AddDays(-1) : (DateTime?)null;
        await DbAsync(db => db.Subscriptions.Where(s => s.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.ProviderCustomerId, "cus_seed_" + id.ToString("N")).SetProperty(x => x.TrialEndsAt, trialEnd), Token));
        return id;
    }

    [Theory]
    [InlineData("start", true)]
    [InlineData("start", false)]
    [InlineData("end", true)]
    [InlineData("end", false)]
    [InlineData("trial", true)]
    [InlineData("trial", false)]
    public async Task AJobWithOneRowThatIsBusyOrFails_DoesTheOthers_AndCountsItAsFailed(string job, bool busy)
    {
        await StartFaultsAsync();
        var ids = new[] { await DueRowAsync(job), await DueRowAsync(job) };
        var done = job == "start" ? SubscriptionStatus.Active : SubscriptionStatus.Ended;
        _fault.ArmOnce(
            nameof(IBillingStore.RunExclusiveAsync),
            () => busy ? new BillingBusyException() : new InvalidOperationException("Injected failure (test)."));

        var result = await RunJobAsync(job);

        result.ShouldBe(new BillingJobResult(1, 1));
        async Task<int> DoneAsync() => await DbAsync(db => db.Subscriptions.CountAsync(s => ids.Contains(s.Id) && s.Status == done, Token));
        (await DoneAsync()).ShouldBe(1);

        (await RunJobAsync(job)).ShouldBe(new BillingJobResult(1, 0), "the next run finishes it");
        (await DoneAsync()).ShouldBe(2);
    }

    private async Task<BillingJobResult> RunJobAsync(string job)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        return job switch
        {
            "start" => await services.GetRequiredService<StartDuePrepaidHandler>().HandleAsync(Token),
            "end" => await services.GetRequiredService<EndExpiredPrepaidHandler>().HandleAsync(Token),
            _ => await services.GetRequiredService<EndExpiredPrepaidTrialsHandler>().HandleAsync(Token),
        };
    }
}
