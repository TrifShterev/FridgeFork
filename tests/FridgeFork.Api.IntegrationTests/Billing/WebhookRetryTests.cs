using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A webhook that fails half way (a step after the first save) must finish the job when the provider delivers it again:
/// the plan is granted or removed, with no second payment, e-mail or audit row.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class WebhookRetryTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private readonly FailOnce _failure = new();

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    private Task StartAsync() => StartBillingAsync(configureServices: Breakable(_failure));

    private Task<int> PaymentsAsync() => DbAsync(db => db.SubscriptionPayments.CountAsync(Token));

    private async Task<int> AuditCountAsync(string action, string targetId) =>
        (await App.AuditAsync(action)).Count(a => a.TargetId == targetId);

    private static FakeWebhookDelivery Of(IEnumerable<FakeWebhookDelivery> deliveries, string type) =>
        deliveries.Single(d => d.Body.Contains("\"" + type + "\"", StringComparison.Ordinal));

    [Theory]
    [InlineData(nameof(IUserAdministration.MarkTrialUsedAsync))]
    [InlineData(nameof(IUserAdministration.SetRoleAsync))]
    public async Task AutoRenewTrialStart_FailingOnce_TheRedeliveryGrantsTheTrial(string failing)
    {
        await StartAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        var completed = Of(Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid), "checkout.session.completed");
        _failure.Arm(failing);

        await ShouldFailAsync(completed);
        _failure.Fired.ShouldBeTrue();
        await ShouldSucceedAsync(completed);

        var stored = await StoredUserAsync(user.Id);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the redelivery grants the trial access");
        stored.ProExpiresAt.ShouldNotBeNull().ShouldBeGreaterThan(Now.AddDays(6));
        stored.TrialUsedAt.ShouldNotBeNull("the redelivery marks the trial used");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Trialing);
        (await PaymentsAsync()).ShouldBe(0);
        MailTo(user.Email).Count().ShouldBe(1, "exactly one contract confirmation");
        (await AuditCountAsync("billing.access-granted", user.Id.ToString())).ShouldBe(1);
        (await App.AuditAsync("billing.trial-started")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task PaidCardInvoice_GrantFailingOnce_TheRedeliveryGrantsThePlan()
    {
        await StartAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var deliveries = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid);
        await ShouldSucceedAsync(Of(deliveries, "checkout.session.completed"));
        var invoicePaid = Of(deliveries, "invoice.paid");
        _failure.Arm(nameof(IUserAdministration.SetRoleAsync));

        await ShouldFailAsync(invoicePaid);
        _failure.Fired.ShouldBeTrue();
        await ShouldSucceedAsync(invoicePaid);

        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the redelivery grants the paid plan");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull().ShouldBeGreaterThan(Now.AddDays(360));
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await PaymentsAsync()).ShouldBe(1);
        MailTo(user.Email).Count().ShouldBe(1);
        (await AuditCountAsync("billing.access-granted", user.Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task PrepaidYear_GrantFailingOnce_TheRedeliveryGrantsThePlan()
    {
        await StartAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid");
        var completed = Of(Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid), "checkout.session.completed");
        _failure.Arm(nameof(IUserAdministration.SetRoleAsync));

        await ShouldFailAsync(completed);
        _failure.Fired.ShouldBeTrue();
        await ShouldSucceedAsync(completed);

        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the redelivery grants the paid year");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull().ShouldBeGreaterThan(Now.AddDays(360));
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await PaymentsAsync()).ShouldBe(1);
        MailTo(user.Email).Count().ShouldBe(1);
        (await AuditCountAsync("billing.access-granted", user.Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task SubscriptionEnd_RevokeFailingOnce_TheRedeliveryRemovesThePaidRole()
    {
        await StartAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        var deleted = Of(Fake.Simulate(checkoutId, FakeCheckoutOutcome.End), "customer.subscription.deleted");
        _failure.Arm(nameof(IUserAdministration.SetRoleAsync));

        await ShouldFailAsync(deleted);
        _failure.Fired.ShouldBeTrue();
        await ShouldSucceedAsync(deleted);

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("the redelivery removes the paid role");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBeNull();
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await PaymentsAsync()).ShouldBe(1);
        (await AuditCountAsync("billing.access-ended", user.Id.ToString())).ShouldBe(1);
    }

    [Theory]
    [InlineData(nameof(IUserAdministration.MarkTrialUsedAsync))]
    [InlineData(nameof(IUserAdministration.SetRoleAsync))]
    public async Task HalfStartedPrepaidTrial_TheSamePostAgain_FinishesIt(string failing)
    {
        await StartAsync();
        var (user, session) = await ConsumerAsync();
        var quote = await QuoteAsync(session.AccessToken, "proYearly", "prepaid");
        var body = new
        {
            plan = "proYearly",
            methodGroup = "prepaid",
            country = "FI",
            wordingVersion = quote.GetProperty("wordingVersion").GetString(),
        };
        _failure.Arm(failing);
        using (var first = await App.PostAsync(Checkout, body, session.AccessToken))
        {
            ((int)first.StatusCode).ShouldBeGreaterThanOrEqualTo(500, await first.Content.ReadAsStringAsync(Token));
        }

        _failure.Fired.ShouldBeTrue();

        using var second = await App.PostAsync(Checkout, body, session.AccessToken);

        var answer = await JsonOfAsync(second, HttpStatusCode.OK);
        answer.GetProperty("trialEndsAt").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);
        var stored = await StoredUserAsync(user.Id);
        var subscription = await StoredSubscriptionAsync(user.Id);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        stored.TrialUsedAt.ShouldNotBeNull();
        stored.ProExpiresAt.ShouldNotBeNull().ShouldBe(subscription.TrialEndsAt.ShouldNotBeNull(), TimeSpan.FromSeconds(1));
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        MailTo(user.Email).Count().ShouldBe(1);
        (await AuditCountAsync("billing.access-granted", user.Id.ToString())).ShouldBe(1);
        (await App.AuditAsync("billing.trial-started")).Count.ShouldBe(1);
    }
}
