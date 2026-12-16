using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The 7-day free trial (plans + pricing update, decisions D1 to D5): auto-renew and prepaid.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class TrialTests(SqlServerFixture database) : BillingTestBase(database)
{
    [Fact]
    public async Task TheQuote_OffersTheTrial_UntilTheAccountHasUsedIt()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();

        var first = await QuoteAsync(session.AccessToken);
        first.GetProperty("trialDays").GetInt32().ShouldBe(7);
        first.GetProperty("trialEndsAt").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);
        first.GetProperty("amountGross").GetDecimal().ShouldBe(49.99m);

        await MarkTrialUsedAsync(session.AccessToken);
        var second = await QuoteAsync(session.AccessToken);
        second.GetProperty("trialDays").GetInt32().ShouldBe(0);
        second.GetProperty("trialEndsAt").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task AnAutoRenewTrial_GrantsAccessAtOnce_ChargesNothing_AndMarksTheTrialUsed()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);

        (await StatusAsync(session.AccessToken)).ShouldBe("trialing");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await StoredUserAsync(user.Id)).TrialUsedAt.ShouldNotBeNull();
        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        subscription.TrialEndsAt.ShouldNotBeNull();
        (await DbAsync(db => db.SubscriptionPayments.SumAsync(p => p.AmountGross, Token))).ShouldBe(0m);
    }

    [Fact]
    public async Task ASecondPurchase_AfterTheTrial_GetsNoSecondTrial()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        await CompleteAsync(checkoutId, "end"); // the provider ends it
        (await StoredUserAsync(user.Id)).TrialUsedAt.ShouldNotBeNull();

        var quote = await QuoteAsync(session.AccessToken);

        quote.GetProperty("trialDays").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task TheTrialWillEndReminder_SendsTheEmail()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);
        var before = MailTo(user.Email).Count();

        await CompleteAsync(checkoutId, "trialWillEnd");

        MailTo(user.Email).Count().ShouldBe(before + 1);
    }

    [Fact]
    public async Task WhenTheTrialEnds_TheFirstChargeMakesItActive()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);

        await CompleteAsync(checkoutId, "trialEnd");

        (await StatusAsync(session.AccessToken)).ShouldBe("active");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.AmountGross > 0m, Token))).ShouldBe(1);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task CancellingDuringTheTrial_EndsItAtTheTrialEnd_WithNoCharge()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, trial: true);

        using var cancel = await App.PostAsync(Mine + "/cancel", new { }, session.AccessToken);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync(Token));
        await CompleteAsync(checkoutId, "trialEnd");

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.AmountGross > 0m, Token))).ShouldBe(0);
    }

    [Fact]
    public async Task WithdrawingDuringTheTrial_IsNoPayment_AndEndsIt()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, trial: true);

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        (await JsonOfAsync(response)).GetProperty("status").GetString().ShouldBe("noPayment");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task APrepaidTrial_NeedsNoPaymentPage_GrantsAccess_AndLapsesWhenUnpaid()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);

        checkoutId.ShouldStartWith("trial_");
        (await StatusAsync(session.AccessToken)).ShouldBe("trialing");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.RenewalMode.ShouldBe(RenewalMode.Prepaid);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(0);

        App.Clock.Advance(TimeSpan.FromDays(8));
        await RunJobAsync();

        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    private async Task RunJobAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<FridgeFork.Application.Billing.EndExpiredPrepaidTrialsHandler>();
        await handler.HandleAsync(Token);
    }
}
