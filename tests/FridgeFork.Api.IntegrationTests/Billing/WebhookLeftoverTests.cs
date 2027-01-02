using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// The customer lock, deliveries that come late or after a refund, a second running subscription, and a withdrawal whose
/// cancellation at the provider failed the first time.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class WebhookLeftoverTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private static FakeWebhookDelivery Of(IEnumerable<FakeWebhookDelivery> deliveries, string type) =>
        deliveries.Single(d => d.Body.Contains("\"" + type + "\"", StringComparison.Ordinal));

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    private static string ObjectIdOf(FakeWebhookDelivery delivery)
    {
        using var json = System.Text.Json.JsonDocument.Parse(delivery.Body);
        return json.RootElement.EnumerateObject().Single(p => p.Name.Equals("objectId", StringComparison.OrdinalIgnoreCase)).Value.GetString()!;
    }

    [Fact]
    public async Task WhileTheCustomersLockIsHeld_ADeliveryIs5xx_AndTheRedeliveryFinishesIt()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var completed = Of(Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid), "checkout.session.completed");
        var customerId = (await Fake.GetCheckoutAsync(checkoutId, Token))!.CustomerId.ShouldNotBeNull();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var holder = scope.ServiceProvider.GetRequiredService<IBillingStore>().RunExclusiveAsync(
            $"customer:{Fake.Provider}:{customerId}",
            TimeSpan.FromSeconds(5),
            async _ =>
            {
                taken.SetResult();
                await release.Task;
                return 0;
            },
            Token);
        await taken.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        try
        {
            await ShouldFailAsync(completed);
            (await DbAsync(db => db.Subscriptions.CountAsync(Token))).ShouldBe(0, "nothing runs without the lock");
        }
        finally
        {
            release.SetResult();
            await holder;
        }

        await ShouldSucceedAsync(completed);
        (await DbAsync(db => db.Subscriptions.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task AnOldInvoiceDeliveredLate_MovesNothingBack()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var first = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid);
        await ShouldSucceedAsync(Of(first, "checkout.session.completed"));
        var renewal = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Renew);
        await ShouldSucceedAsync(Of(renewal, "invoice.paid"));
        var period = (await StoredSubscriptionAsync(user.Id)).CurrentPeriodEnd.ShouldNotBeNull();
        var expires = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();

        // The first period's invoice is reported only now (its delivery of the purchase was never sent).
        await ShouldSucceedAsync(Of(first, "invoice.paid"));

        (await StoredSubscriptionAsync(user.Id)).CurrentPeriodEnd.ShouldBe(period);
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(expires);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(2);
    }

    [Theory]
    [InlineData("refunded")]
    [InlineData("ended")]
    public async Task AnInvoiceOfARefundedOrEndedSubscription_GivesNoAccess(string what)
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var events = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid);
        await ShouldSucceedAsync(Of(events, "checkout.session.completed"));
        var invoicePaid = Of(events, "invoice.paid");
        if (what == "refunded")
        {
            await ShouldSucceedAsync(invoicePaid);
            await DbAsync(db => db.SubscriptionPayments.ExecuteUpdateAsync(s => s.SetProperty(p => p.RefundedAmount, p => p.AmountGross), Token));
            await using var scope = App.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Application.Abstractions.Admin.IUserAdministration>()
                .SetRoleAsync(user.Id, Domain.Common.RoleLevel.User, null, clearPlanRequest: false, Token);
        }
        else
        {
            await ShouldSucceedAsync(Of(Fake.Simulate(checkoutId, FakeCheckoutOutcome.End), "customer.subscription.deleted"));
        }

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        var invoiceId = ObjectIdOf(invoicePaid);

        await ShouldSucceedAsync(Fake.CreateDelivery("evt_after_" + what, "invoice.paid", invoiceId));

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenOneOfTwoRunningSubscriptionsEnds_TheOtherKeepsTheAccess()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var first = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        var second = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        await CompleteAsync(first);
        await CompleteAsync(second);
        (await DbAsync(db => db.Subscriptions.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(2);

        await CompleteAsync(second, "end");

        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the first subscription still runs");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull().ShouldBeGreaterThan(Now.AddDays(360));

        await CompleteAsync(first, "end");
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task AWithdrawalWhoseProviderCancelFailed_CancelsAgainOnTheRetry()
    {
        var fault = new Fault();
        await StartBillingAsync(configureServices: services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(provider => ArmedProxy.Wrap<IPaymentGateway>(provider.GetRequiredService<FakePaymentGateway>(), fault));
        });
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var providerSubscriptionId = (await StoredSubscriptionAsync(user.Id)).ProviderSubscriptionId!;
        fault.Arm(nameof(IPaymentGateway.CancelNowAsync), () => new PaymentProviderException("down (test)"));
        using (var first = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken))
        {
            await JsonOfAsync(first);
        }

        fault.Fired.ShouldBeGreaterThan(0);
        (await Fake.GetSubscriptionAsync(providerSubscriptionId, Token))!.Status.ShouldNotBe(ProviderSubscriptionStatus.Ended);
        fault.Disarm();

        using var second = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        await JsonOfAsync(second);

        (await Fake.GetSubscriptionAsync(providerSubscriptionId, Token))!.Status.ShouldBe(ProviderSubscriptionStatus.Ended);
    }
}
