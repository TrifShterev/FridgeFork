using System.Net;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// The connection to the payment provider is lost: the answer is 502, and a refund whose outcome is unknown stays
/// <c>Pending</c> so that the repeat cannot pay twice. Also the customer id of a prepaid trial, stored before its pay page.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class ProviderConnectionTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private readonly Fault _fault = new();
    private readonly Interleave _hook = new();

    [GeneratedRegex(@"https?://[^/\s]+(?<path>/api/v1/billing/renew\?token=[^\s]+)")]
    private static partial Regex PayLink();

    private Task StartFaultsAsync() => StartBillingAsync(configureServices: BillingFaults.Wire(_fault, _hook));

    [Fact]
    public async Task ACallThatCannotReachTheProvider_Is502_AndChangesNothing()
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        _fault.Arm(nameof(IPaymentGateway.CancelAtPeriodEndAsync), () => new PaymentProviderUnreachableException());

        using var response = await App.PostAsync("/api/v1/me/subscription/cancel", new { }, session.AccessToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
    }

    private async Task<(TestUser User, ApiSession Admin, SubscriptionPayment Payment)> PaidSubscriberAsync()
    {
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var admin = await AdminAsync();
        return (user, admin, await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token)));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ARefundWithAnUnknownOutcome_StaysPending_AndTheRepeatDoesNotPayTwice(bool endAccess, bool wholeRemaining)
    {
        await StartFaultsAsync();
        var (user, admin, payment) = await PaidSubscriberAsync();
        var url = $"/api/v1/admin/users/{user.Id}/refunds";
        var body = new { paymentId = payment.Id, kind = "goodwill", amount = wholeRemaining ? (decimal?)null : 5m, reason = "Goodwill.", endAccess };
        // The provider makes the refund; its answer never arrives.
        _hook.After(nameof(IPaymentGateway.RefundAsync), () => throw new PaymentProviderUnreachableException());

        using var lost = await App.PostAsync(url, body, admin.AccessToken);

        _hook.Fired.ShouldBeTrue();
        await lost.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        var waiting = await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(Token));
        waiting.Status.ShouldBe(RefundStatus.Pending);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);

        using var again = await App.PostAsync(url, body, admin.AccessToken);

        again.StatusCode.ShouldBe(HttpStatusCode.Created, await again.Content.ReadAsStringAsync(Token));
        var stored = await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(Token));
        stored.Id.ShouldBe(waiting.Id, "the same idempotency key");
        stored.Status.ShouldBe(RefundStatus.Succeeded);
        (await Fake.ListRefundsAsync(payment.ProviderPaymentRef!, Token)).ShouldHaveSingleItem().Amount.ShouldBe(stored.Amount);
        (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).RefundedAmount.ShouldBe(stored.Amount);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(endAccess ? SubscriptionStatus.Ended : SubscriptionStatus.Active);
    }

    [Fact]
    public async Task ARefusedRefund_IsMarkedFailed_AndFreesTheAmount()
    {
        await StartFaultsAsync();
        var (user, admin, payment) = await PaidSubscriberAsync();
        _fault.Arm(nameof(IPaymentGateway.RefundAsync), () => new PaymentProviderException("refused (test)"));

        using var response = await App.PostAsync(
            $"/api/v1/admin/users/{user.Id}/refunds", new { paymentId = payment.Id, kind = "goodwill", reason = "Goodwill." }, admin.AccessToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        (await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(Token))).Status.ShouldBe(RefundStatus.Failed);
        (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).RefundedAmount.ShouldBe(0m);
    }

    [Fact]
    public async Task APayLinkOpenedInAPrepaidTrial_StoresTheCustomerOnTheRow_BeforeAnyPayment()
    {
        await StartFaultsAsync();
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        (await StoredSubscriptionAsync(user.Id)).ProviderCustomerId.ShouldBeNull("the trial starts without the provider");
        var mail = MailTo(user.Email).Single(m => m.Contains("/billing/renew", StringComparison.Ordinal));

        using var open = await App.SendAsync(HttpMethod.Get, PayLink().Match(mail).Groups["path"].Value);

        open.StatusCode.ShouldBe(HttpStatusCode.Redirect, await open.Content.ReadAsStringAsync(Token));
        var sessionId = System.Web.HttpUtility.ParseQueryString(open.Headers.Location!.Query)["session_id"]!;
        var row = await StoredSubscriptionAsync(user.Id);
        row.ProviderCustomerId.ShouldNotBeNull();
        row.Status.ShouldBe(SubscriptionStatus.Trialing);
        Fake.CustomerContact(row.ProviderCustomerId!)!.UserId.ShouldBe(user.Id);
        (await Fake.GetCheckoutAsync(sessionId, Token))!.CustomerId.ShouldBe(row.ProviderCustomerId);
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(0);
    }
}
