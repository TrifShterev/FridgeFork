using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Payment webhooks (Fake gateway, signed), access, cancel / resume and the deferred starts.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class SubscriptionFlowTests(SqlServerFixture database) : BillingTestBase(database)
{
    [Fact]
    public async Task APaidCheckout_GrantsTheRole_SetsTheExpiryWithGrace_AndSendsTheConfirmation()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        await BuyAsync(session.AccessToken, "proYearly");

        (await StatusAsync(session.AccessToken)).ShouldBe("active");
        (await RolesOfAsync(user.Id)).ShouldContain(Roles.Pro);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var stored = await StoredUserAsync(user.Id);
        stored.ProExpiresAt.ShouldNotBeNull();
        stored.ProExpiresAt!.Value.ShouldBe(subscription.CurrentPeriodEnd!.Value.AddDays(3), TimeSpan.FromSeconds(1), "period end + the 3-day grace of an auto-renewing plan");
        var consent = await DbAsync(db => db.ImmediateStartConsents.AsNoTracking().SingleAsync(c => c.UserId == user.Id, Token));
        consent.ConfirmationSentAt.ShouldNotBeNull();
        consent.SubscriptionId.ShouldBe(subscription.Id);
        MailTo(user.Email).ShouldContain(m => m.Contains(subscription.Id.ToString("D")), "the confirmation carries the contract reference");
    }

    [Fact]
    public async Task ReplayingAWebhook_IsANoOp()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var fake = scope.ServiceProvider.GetRequiredService<FridgeFork.Infrastructure.Payments.FakePaymentGateway>();
        var deliveries = fake.Simulate(checkoutId, FridgeFork.Infrastructure.Payments.FakeCheckoutOutcome.Paid);
        foreach (var delivery in deliveries)
        {
            await PostWebhookAsync(delivery.Body, delivery.Signature);
        }

        var mails = App.Emails.Sent.Count;
        foreach (var delivery in deliveries)
        {
            using var replay = await PostWebhookAsync(delivery.Body, delivery.Signature);
            (await JsonOfAsync(replay)).GetProperty("outcome").GetString().ShouldNotBe("processed");
        }

        App.Emails.Sent.Count.ShouldBe(mails, "no second confirmation");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(1);
        (await DbAsync(db => db.Subscriptions.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task AWebhookWithABadSignature_Is400_AndChangesNothing()
    {
        await StartBillingAsync();

        using var response = await PostWebhookAsync("{\"id\":\"evt_1\",\"type\":\"invoice.paid\"}", "t=1,v1=deadbeef");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Token));
        (await DbAsync(db => db.PaymentWebhookEvents.CountAsync(Token))).ShouldBe(0);
    }

    private async Task<HttpResponseMessage> PostWebhookAsync(string body, string signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        request.Headers.Add("Stripe-Signature", signature);
        return await App.Client.SendAsync(request, Token);
    }

    [Fact]
    public async Task ADelayedPayment_GivesNoAccessUntilItSucceeds()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");

        await CompleteAsync(checkoutId, "pending");
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await StatusAsync(session.AccessToken)).ShouldNotBe("active");

        await CompleteAsync(checkoutId, "asyncSucceeded");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await StatusAsync(session.AccessToken)).ShouldBe("active");
    }

    [Fact]
    public async Task AFailedDelayedPayment_GivesNoAccess()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");

        await CompleteAsync(checkoutId, "pending");
        await CompleteAsync(checkoutId, "asyncFailed");

        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await StatusAsync(session.AccessToken)).ShouldNotBe("active");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task APrepaidYear_PaidNow_GrantsAccess_WithoutRenewal()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        await BuyAsync(session.AccessToken, "proYearly", "prepaid");

        var json = (await SubscriptionOfAsync(session.AccessToken)).GetProperty("subscription");
        json.GetProperty("status").GetString().ShouldBe("active");
        json.GetProperty("renewalMode").GetString().ShouldBe("prepaid");
        json.GetProperty("canCancel").GetBoolean().ShouldBeFalse("a prepaid year does not renew");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task Cancel_KeepsAccessToThePeriodEnd_AndResumeUndoesIt()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "premiumMonthly");

        using (var cancel = await App.PostAsync(Mine + "/cancel", null, session.AccessToken))
        {
            (await JsonOfAsync(cancel)).GetProperty("status").GetString().ShouldBe("cancelAtPeriodEnd");
        }

        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("access continues");
        using (var again = await App.PostAsync(Mine + "/cancel", null, session.AccessToken))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.OK, "repeating a cancel is harmless");
        }

        using (var resume = await App.PostAsync(Mine + "/resume", null, session.AccessToken))
        {
            var json = await JsonOfAsync(resume);
            json.GetProperty("status").GetString().ShouldBe("active");
            json.GetProperty("canCancel").GetBoolean().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task CancelOnAPrepaidYear_Is409_SubscriptionNotRenewing()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", "prepaid");

        using var response = await App.PostAsync(Mine + "/cancel", null, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("subscription-not-renewing");
    }

    [Fact]
    public async Task CancelWithoutASubscription_Is409_NoSubscription()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();

        using var response = await App.PostAsync(Mine + "/cancel", null, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("no-subscription");
    }

    [Fact]
    public async Task TheSubscription_IsPrivateToItsOwner()
    {
        await StartBillingAsync();
        var (_, owner) = await ConsumerAsync();
        var (_, other) = await ConsumerAsync();
        await BuyAsync(owner.AccessToken);

        (await StatusAsync(other.AccessToken)).ShouldBe("none");
        using var cancel = await App.PostAsync(Mine + "/cancel", null, other.AccessToken);
        cancel.StatusCode.ShouldBe(HttpStatusCode.Conflict, "the other account has no subscription to cancel");
        using var withdraw = await App.PostAsync(Withdraw, new { confirm = true }, other.AccessToken);
        withdraw.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await StatusAsync(owner.AccessToken)).ShouldBe("active");
    }

    [Fact]
    public async Task ASubscriber_CannotBeRoleChangedByAnAdmin_ButCanCancelThePlanItself()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var admin = await AdminAsync();

        using var change = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{user.Id}/role", new { role = "user" }, admin.AccessToken);
        var problem = await change.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("plan-managed-by-subscription");

        using var free = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "free" }, await RefreshedTokenAsync(session));
        free.StatusCode.ShouldBe(HttpStatusCode.NoContent, await free.Content.ReadAsStringAsync(Token));
        (await StatusAsync(session.AccessToken)).ShouldBe("cancelAtPeriodEnd");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the paid period keeps running");
    }

    [Fact]
    public async Task APrepaidSubscriber_CannotUseThePlanDowngrade()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", "prepaid");

        using var free = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "free" }, await RefreshedTokenAsync(session));

        free.StatusCode.ShouldBe(HttpStatusCode.Conflict, await free.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task ACancelledPremiumSubscription_CannotBeMovedToPro()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "premiumYearly");
        var bearer = await RefreshedTokenAsync(session);
        using (var cancel = await App.PostAsync(Mine + "/cancel", null, bearer))
        {
            (await JsonOfAsync(cancel)).GetProperty("status").GetString().ShouldBe("cancelAtPeriodEnd");
        }

        using var toPro = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "pro" }, bearer);

        var problem = await toPro.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("subscription-canceled");
        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Tier.ShouldBe(BillingTier.Premium);
        stored.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        (await PlanChangeAuditsAsync(stored.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task AnActivePremiumSubscription_MovesToPro_AndKeepsPremiumUntilTheRenewal()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "premiumYearly");

        using var toPro = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "pro" }, await RefreshedTokenAsync(session));

        toPro.StatusCode.ShouldBe(HttpStatusCode.NoContent, await toPro.Content.ReadAsStringAsync(Token));
        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Tier.ShouldBe(BillingTier.Pro);
        stored.Status.ShouldBe(SubscriptionStatus.Active);
        (await RolesOfAsync(user.Id)).ShouldContain(Roles.Premium);
        (await PlanChangeAuditsAsync(stored.Id)).ShouldBe(1);
    }

    private Task<int> PlanChangeAuditsAsync(Guid subscriptionId) =>
        DbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "billing.plan-change-scheduled" && a.TargetId == subscriptionId.ToString(), Token));

    [Fact]
    public async Task TheExport_ContainsTheBillingRecords()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);

        using var response = await App.GetAsync("/api/v1/me/export", session.AccessToken);

        var json = await JsonOfAsync(response);
        var billing = json.GetProperty("data").GetProperty("billing");
        billing.GetProperty("subscriptions").GetArrayLength().ShouldBe(1);
        billing.GetProperty("payments").GetArrayLength().ShouldBe(1);
    }
}
