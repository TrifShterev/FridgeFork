using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// Decision E of 2026-12-15, personal subscriptions: a failed renewal (or the first charge after a trial) shows a message and
/// sends one e-mail per failed invoice, never cuts access while the provider retries, and is forgotten when the invoice is paid,
/// the subscription ends, or it is withdrawn / refunded with access ended. Driven by the fake gateway's <c>paymentFailed</c> outcome.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class PaymentFailedTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static readonly Dictionary<string, string?> Grace = new() { ["Billing:AccessGraceDays"] = "3" };

    // The test users get the Bulgarian text by default: the hosted pay link (the fake host) tells the failed-payment mail apart in any language.
    private static bool IsFailureMail(string mail) => mail.Contains(FakePaymentGateway.HostedUrlBase, StringComparison.Ordinal);

    private FakePaymentGateway Fake() => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    private async Task<HttpResponseMessage> PostWebhookAsync(FakeWebhookDelivery delivery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        request.Headers.Add("Stripe-Signature", delivery.Signature);
        return await App.Client.SendAsync(request, Token);
    }

    private async Task<JsonElement> MeAsync(string bearer)
    {
        using var response = await App.GetAsync("/api/v1/me", bearer);
        return await JsonOfAsync(response);
    }

    private static bool IsSet(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    private async Task<(TestUser User, ApiSession Session, string CheckoutId)> PaidSubscriberAsync(string plan = "proMonthly", bool trial = false)
    {
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, plan, "autoRenew", trial);
        return (user, session, checkoutId);
    }

    // ---------------------------------------------------------------- the failure

    [Fact]
    public async Task AFailedRenewal_ShowsOnMe_TheSubscription_AndTheAdminView_WithTheHostedUrl_AndKeepsAccess()
    {
        await StartBillingAsync(Grace);
        var (user, session, checkoutId) = await PaidSubscriberAsync();
        var accessBefore = (await StoredUserAsync(user.Id)).ProExpiresAt;
        var rolesBefore = await RolesOfAsync(user.Id);
        var admin = await AdminAsync();
        (IsSet(await MeAsync(session.AccessToken), "paymentFailedAt")).ShouldBeFalse("nothing failed yet");

        await CompleteAsync(checkoutId, "paymentFailed");

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.PaymentFailedAt.ShouldNotBeNull();
        stored.PaymentFailedInvoiceId.ShouldNotBeNullOrWhiteSpace();
        var hosted = FakePaymentGateway.HostedUrlBase + stored.PaymentFailedInvoiceId;

        IsSet(await MeAsync(session.AccessToken), "paymentFailedAt").ShouldBeTrue("GET /me drives the app-wide banner");
        var mine = (await SubscriptionOfAsync(session.AccessToken)).GetProperty("subscription");
        IsSet(mine, "paymentFailedAt").ShouldBeTrue();
        mine.GetProperty("payInvoiceUrl").GetString().ShouldBe(hosted);
        using var billing = await App.GetAsync($"/api/v1/admin/users/{user.Id}/billing", admin.AccessToken);
        var adminSubscription = (await JsonOfAsync(billing)).GetProperty("subscriptions")[0].GetProperty("subscription");
        IsSet(adminSubscription, "paymentFailedAt").ShouldBeTrue("the admin sees the open failure too");

        (await RolesOfAsync(user.Id)).ShouldBe(rolesBefore, "no role change while the provider retries");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore, "the plan end is not moved or cut");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await StatusAsync(session.AccessToken)).ShouldBe("active");
    }

    [Fact]
    public async Task TheSameInvoiceFailingTwice_SendsOneEmail_AndWritesOneAuditRow_AndKeepsTheFirstFailureTime()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync();

        await CompleteAsync(checkoutId, "paymentFailed");
        var first = await StoredSubscriptionAsync(user.Id);
        await CompleteAsync(checkoutId, "paymentFailed"); // a provider retry of the same invoice

        MailTo(user.Email).Count(IsFailureMail).ShouldBe(1);
        var audit = await App.AuditAsync("billing.payment-failed");
        audit.Count.ShouldBe(1);
        audit[0].TargetId.ShouldBe(first.Id.ToString());
        var second = await StoredSubscriptionAsync(user.Id);
        second.PaymentFailedAt.ShouldBe(first.PaymentFailedAt);
        second.PaymentFailedInvoiceId.ShouldBe(first.PaymentFailedInvoiceId);
    }

    [Fact]
    public async Task TheEmail_CarriesTheHostedPayLink_TheAmount_AndTheContractReference()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync("proMonthly");

        await CompleteAsync(checkoutId, "paymentFailed");

        var stored = await StoredSubscriptionAsync(user.Id);
        var mail = MailTo(user.Email).Single(IsFailureMail);
        mail.ShouldContain(FakePaymentGateway.HostedUrlBase + stored.PaymentFailedInvoiceId);
        mail.ShouldContain("Pro");
        mail.ShouldContain(stored.Id.ToString("D"));
        mail.ShouldNotContain("account?tab=plan", Case.Insensitive, "the hosted link replaces the plan-page fallback");
    }

    [Fact]
    public async Task AFailedFirstCharge_AfterATrial_IsRecordedAndEmailedToo()
    {
        await StartBillingAsync(Grace);
        var (user, session, checkoutId) = await PaidSubscriberAsync("proYearly", trial: true);
        var accessBefore = (await StoredUserAsync(user.Id)).ProExpiresAt;

        await CompleteAsync(checkoutId, "paymentFailed");

        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();
        IsSet(await MeAsync(session.AccessToken), "paymentFailedAt").ShouldBeTrue();
        MailTo(user.Email).Count(IsFailureMail).ShouldBe(1);
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task AThrowingEmailSender_DoesNotFailTheWebhook_AndTheFailureIsStillRecorded()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync();
        App.Emails.Fail = true;

        var result = await CompleteAsync(checkoutId, "paymentFailed");

        result.GetProperty("deliveries").GetInt32().ShouldBeGreaterThan(0);
        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();
        (await App.AuditAsync("billing.payment-failed")).Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- clearing

    [Fact]
    public async Task APaidRetry_ClearsBothFields_AndRecordsThePayment()
    {
        await StartBillingAsync();
        var (user, session, checkoutId) = await PaidSubscriberAsync();
        await CompleteAsync(checkoutId, "paymentFailed");
        var subscriptionId = (await StoredSubscriptionAsync(user.Id)).Id;
        var payments = await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == subscriptionId, Token));

        await CompleteAsync(checkoutId, "renew");

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
        IsSet(await MeAsync(session.AccessToken), "paymentFailedAt").ShouldBeFalse();
        var mine = (await SubscriptionOfAsync(session.AccessToken)).GetProperty("subscription");
        IsSet(mine, "paymentFailedAt").ShouldBeFalse();
        IsSet(mine, "payInvoiceUrl").ShouldBeFalse();
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == stored.Id, Token))).ShouldBe(payments + 1);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task TheProviderGivingUp_ClearsTheFailure_AndEndsAccess()
    {
        await StartBillingAsync();
        var (user, session, checkoutId) = await PaidSubscriberAsync();
        await CompleteAsync(checkoutId, "paymentFailed");

        await CompleteAsync(checkoutId, "end");

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Status.ShouldBe(SubscriptionStatus.Ended);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
        IsSet(await MeAsync(session.AccessToken), "paymentFailedAt").ShouldBeFalse();
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("access ended");
    }

    [Fact]
    public async Task AWithdrawal_ClearsTheFailure()
    {
        await StartBillingAsync();
        var (user, session, checkoutId) = await PaidSubscriberAsync("proYearly");
        await CompleteAsync(checkoutId, "paymentFailed");
        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();

        using var withdraw = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        withdraw.StatusCode.ShouldBe(HttpStatusCode.OK, await withdraw.Content.ReadAsStringAsync(Token));

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Status.ShouldBe(SubscriptionStatus.Withdrawn);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
    }

    [Fact]
    public async Task AnAdminRefund_WithEndAccess_ClearsTheFailure()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync("proYearly");
        var admin = await AdminAsync();
        var paymentId = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).Id;
        await CompleteAsync(checkoutId, "paymentFailed");

        using var response = await App.PostAsync($"/api/v1/admin/users/{user.Id}/refunds", new { paymentId, kind = "goodwill", reason = "Goodwill.", endAccess = true }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var stored = await StoredSubscriptionAsync(user.Id);
        stored.Status.ShouldBe(SubscriptionStatus.Ended);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
    }

    [Fact]
    public async Task AnAdminRefund_WithoutEndAccess_LeavesTheFailureOpen()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync("proYearly");
        var admin = await AdminAsync();
        var paymentId = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).Id;
        await CompleteAsync(checkoutId, "paymentFailed");

        using var response = await App.PostAsync($"/api/v1/admin/users/{user.Id}/refunds", new { paymentId, kind = "goodwill", reason = "Goodwill.", amount = 1.00m }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task AnOutOfOrderFailure_ForAnAlreadyPaidInvoice_DoesNothing()
    {
        await StartBillingAsync();
        var (user, _, checkoutId) = await PaidSubscriberAsync();
        await CompleteAsync(checkoutId, "paymentFailed");
        var invoiceId = (await StoredSubscriptionAsync(user.Id)).PaymentFailedInvoiceId.ShouldNotBeNull();
        await CompleteAsync(checkoutId, "renew"); // the invoice is paid now
        var mails = MailTo(user.Email).Count(IsFailureMail);
        var audits = (await App.AuditAsync("billing.payment-failed")).Count;

        using var late = await PostWebhookAsync(Fake().CreateDelivery("evt_late_failed", "invoice.payment_failed", invoiceId));

        late.StatusCode.ShouldBe(HttpStatusCode.OK, await late.Content.ReadAsStringAsync(Token));
        var stored = await StoredSubscriptionAsync(user.Id);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.PaymentFailedInvoiceId.ShouldBeNull();
        MailTo(user.Email).Count(IsFailureMail).ShouldBe(mails);
        (await App.AuditAsync("billing.payment-failed")).Count.ShouldBe(audits);
    }

    [Fact]
    public async Task ACancelledSubscription_StillShowsTheOpenFailure_UntilItIsPaidOrEnds()
    {
        await StartBillingAsync();
        var (user, session, checkoutId) = await PaidSubscriberAsync();
        await CompleteAsync(checkoutId, "paymentFailed");

        using var cancel = await App.PostAsync(Mine + "/cancel", null, session.AccessToken);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync(Token));

        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();
        IsSet(await MeAsync(session.AccessToken), "paymentFailedAt").ShouldBeTrue();
    }

    // ---------------------------------------------------------------- the plan end while a renewal is unpaid

    [Fact]
    public async Task TheSubscriptionUpdate_ArrivingBeforeTheFailure_KeepsThePlanEnd()
    {
        await StartBillingAsync(Grace);
        var (user, _, checkoutId) = await PaidSubscriberAsync();
        var accessBefore = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();
        var subscription = await StoredSubscriptionAsync(user.Id);
        var deliveries = Fake().Simulate(checkoutId, FakeCheckoutOutcome.PaymentFailed); // [invoice.payment_failed, customer.subscription.updated]

        using var updated = await PostWebhookAsync(deliveries[1]);
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync(Token));
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore, "past due alone neither cuts nor extends access");
        (await StoredSubscriptionAsync(user.Id)).CurrentPeriodEnd.ShouldBe(subscription.CurrentPeriodEnd);

        using var failed = await PostWebhookAsync(deliveries[0]);
        failed.StatusCode.ShouldBe(HttpStatusCode.OK, await failed.Content.ReadAsStringAsync(Token));
        (await StoredSubscriptionAsync(user.Id)).PaymentFailedAt.ShouldNotBeNull();
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        MailTo(user.Email).Count(IsFailureMail).ShouldBe(1);
    }

    [Fact]
    public async Task PayingTheFailedRenewal_ClearsTheFailure_AndMovesThePlanEndToItsPeriodPlusGrace()
    {
        await StartBillingAsync(Grace);
        var (user, _, checkoutId) = await PaidSubscriberAsync();
        var accessBefore = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();
        await CompleteAsync(checkoutId, "paymentFailed");
        var failed = Fake().Invoice((await StoredSubscriptionAsync(user.Id)).PaymentFailedInvoiceId.ShouldNotBeNull());
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore);

        await CompleteAsync(checkoutId, "renew");

        var stored = await StoredSubscriptionAsync(user.Id);
        stored.PaymentFailedAt.ShouldBeNull();
        stored.CurrentPeriodStart.ShouldBe(failed.PeriodStart);
        stored.CurrentPeriodEnd.ShouldBe(failed.PeriodEnd);
        var after = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();
        after.ShouldBe(failed.PeriodEnd.AddDays(3));
        after.ShouldBeGreaterThan(accessBefore);
    }

    [Fact]
    public async Task APaidInvoice_EndingAtOrBeforeThePaidThroughPoint_DuringAnOpenFailure_KeepsTheFailureAndTheAccess()
    {
        await StartBillingAsync(Grace);
        var (user, _, checkoutId) = await PaidSubscriberAsync();
        await CompleteAsync(checkoutId, "paymentFailed");
        var subscription = await StoredSubscriptionAsync(user.Id);
        var accessBefore = (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldNotBeNull();
        var paidThrough = await DbAsync(db => db.SubscriptionPayments.Where(p => p.SubscriptionId == subscription.Id).MaxAsync(p => p.PeriodEnd, Token));
        var payments = await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == subscription.Id, Token));
        Fake().AddInvoice(new InvoiceSnapshot(
            "in_probe_old", subscription.ProviderSubscriptionId, null, Paid: true, "pi_probe_old", PaymentMethodType.Card,
            paidThrough.AddDays(-10), paidThrough, 4m, 0.8m, 4.8m, "EUR", paidThrough.AddDays(-10)));

        using var response = await PostWebhookAsync(Fake().CreateDelivery("evt_probe_old", "invoice.paid", "in_probe_old"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var stored = await StoredSubscriptionAsync(user.Id);
        stored.PaymentFailedAt.ShouldNotBeNull("an invoice for time that was already paid does not settle the unpaid renewal");
        stored.PaymentFailedInvoiceId.ShouldBe(subscription.PaymentFailedInvoiceId);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(p => p.SubscriptionId == subscription.Id, Token))).ShouldBe(payments + 1, "it is still recorded");
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(accessBefore);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- the account's own data only

    [Fact]
    public async Task AnotherUsersFailure_IsNeverShown()
    {
        await StartBillingAsync();
        var (_, _, checkoutId) = await PaidSubscriberAsync();
        var (_, other) = await ConsumerAsync();

        await CompleteAsync(checkoutId, "paymentFailed");

        IsSet(await MeAsync(other.AccessToken), "paymentFailedAt").ShouldBeFalse();
    }
}
