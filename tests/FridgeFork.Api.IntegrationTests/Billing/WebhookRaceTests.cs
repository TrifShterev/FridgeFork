using System.Net;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// An action of the customer or an admin with a webhook of the same subscription in the middle of it (<see cref="Interleave"/>):
/// both changes must be there afterwards. The numbers are those of the race table of the billing-row-races round (1 to 3b,
/// 6a, 6b, 7, 11); 4 and 5 are in <c>BusinessRaceTests</c>, 8 to 10 in <c>BillingJobRaceTests</c>.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class WebhookRaceTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private const string Cancel = "/api/v1/me/subscription/cancel?lang=en";
    private const string Resume = "/api/v1/me/subscription/resume?lang=en";
    private const string Plan = "/api/v1/me/plan";

    private static readonly string[] CancellationSubjects =
        ["Your FridgeFork subscription is cancelled", "Абонаментът Ви за FridgeFork е прекратен", "FridgeFork-tilauksesi on peruutettu"];

    private static readonly string[] ResumedSubjects =
        ["Your FridgeFork subscription continues", "Абонаментът Ви за FridgeFork продължава", "FridgeFork-tilauksesi jatkuu"];

    private readonly Interleave _hook = new();

    [GeneratedRegex(@"https?://[^/\s]+(?<path>/api/v1/billing/renew\?token=[^\s]+)")]
    private static partial Regex PayLink();

    private Task StartRaceAsync() => StartBillingAsync(configureServices: Interleave.Wire(_hook));

    private static FakeWebhookDelivery Only(IEnumerable<FakeWebhookDelivery> deliveries, string type) =>
        deliveries.Single(d => d.Body.Contains($"\"{type}\"", StringComparison.Ordinal));

    private int MailsWith(string email, string[] subjects) =>
        App.Emails.Sent.Count(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && subjects.Contains(m.Subject));

    private async Task<DateTime> ProviderPeriodEndAsync(Subscription row) =>
        (await Fake.GetSubscriptionAsync(row.ProviderSubscriptionId!, Token))!.CurrentPeriodEnd!.Value;

    private async Task PostOkAsync(string path, object body, string bearer)
    {
        using var response = await App.PostAsync(path, body, bearer);
        _ = await JsonOfAsync(response);
    }

    private async Task ChangePlanAsync(string plan, string bearer)
    {
        using var response = await App.SendAsync(HttpMethod.Put, Plan, new { plan }, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Buys an auto-renewing plan and lets the provider renew it; only <c>invoice.paid</c> is kept for later.</summary>
    private async Task<(TestUser User, ApiSession Session, DateTime OldEnd, DateTime NewEnd, FakeWebhookDelivery Paid)> RenewedAtProviderAsync(
        string plan = "proMonthly")
    {
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, plan);
        var before = await StoredSubscriptionAsync(user.Id);
        var paid = Only(Fake.Simulate(checkoutId, FakeCheckoutOutcome.Renew), "invoice.paid");
        var newEnd = await ProviderPeriodEndAsync(before);
        newEnd.ShouldBeGreaterThan(before.CurrentPeriodEnd!.Value.AddDays(1), "the fake renewed the period");
        return (user, session, before.CurrentPeriodEnd!.Value, newEnd, paid);
    }

    private async Task ShouldBeCancelledWithTheNewPeriodAsync(TestUser user, DateTime newEnd)
    {
        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        row.CurrentPeriodEnd!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the period the renewal paid for must not be moved back");
        (await StoredUserAsync(user.Id)).ProExpiresAt!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the plan runs until the paid period end");
        MailsWith(user.Email, CancellationSubjects).ShouldBe(1, "one cancellation e-mail");
    }

    [Fact]
    public async Task R01_Cancel_WithARenewalPaidInTheMiddle_KeepsTheNewPeriod()
    {
        await StartRaceAsync();
        var (user, session, _, newEnd, paid) = await RenewedAtProviderAsync();
        _hook.DeliverDuring(nameof(IPaymentGateway.CancelAtPeriodEndAsync), DeliverAsync, paid);

        await PostOkAsync(Cancel, new { }, session.AccessToken);
        await _hook.FinishAsync();

        await ShouldBeCancelledWithTheNewPeriodAsync(user, newEnd);
        (await App.AuditAsync("billing.subscription-canceled")).Count.ShouldBe(1, "one audit row");
    }

    [Fact]
    public async Task R02_Resume_WithAFailedPaymentInTheMiddle_KeepsTheFailureMark()
    {
        await StartRaceAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "proMonthly");
        await PostOkAsync(Cancel, new { }, session.AccessToken);
        var failed = Only(Fake.Simulate(checkoutId, FakeCheckoutOutcome.PaymentFailed), "invoice.payment_failed");
        var invoiceId = Fake.OpenInvoiceOf((await StoredSubscriptionAsync(user.Id)).ProviderSubscriptionId!);
        _hook.DeliverDuring(nameof(IPaymentGateway.ResumeAsync), DeliverAsync, failed);

        await PostOkAsync(Resume, new { }, session.AccessToken);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.Active, "renewing again");
        row.PaymentFailedAt.ShouldNotBeNull("the failed-payment mark of the webhook must stay");
        row.PaymentFailedInvoiceId.ShouldBe(invoiceId);
        row.CanceledAt.ShouldBeNull();
        MailsWith(user.Email, ResumedSubjects).ShouldBe(1, "one e-mail about the resume");
        (await App.AuditAsync("billing.subscription-resumed")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task R03a_PlanChangeToFree_WithARenewalPaidInTheMiddle_KeepsTheNewPeriod()
    {
        await StartRaceAsync();
        var (user, session, _, newEnd, paid) = await RenewedAtProviderAsync();
        var bearer = await RefreshedTokenAsync(session);
        _hook.DeliverDuring(nameof(IPaymentGateway.CancelAtPeriodEndAsync), DeliverAsync, paid);

        await ChangePlanAsync("free", bearer);
        await _hook.FinishAsync();

        await ShouldBeCancelledWithTheNewPeriodAsync(user, newEnd);
        (await App.AuditAsync("billing.plan-change-scheduled")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task R03b_PremiumToPro_WithARenewalPaidInTheMiddle_KeepsTheNewPeriod()
    {
        await StartRaceAsync();
        var (user, session, _, newEnd, paid) = await RenewedAtProviderAsync("premiumMonthly");
        var bearer = await RefreshedTokenAsync(session);
        _hook.DeliverDuring(nameof(IPaymentGateway.ChangeTierAsync), DeliverAsync, paid);

        await ChangePlanAsync("pro", bearer);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Tier.ShouldBe(BillingTier.Pro);
        row.CurrentPeriodEnd!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the period the renewal paid for must not be moved back");
        (await App.AuditAsync("billing.plan-change-scheduled")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task R06a_WithdrawingAPrepaidTrial_WhileItsPayLinkIsPaid_GivesTheMoneyBack()
    {
        await StartRaceAsync();
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        var payPage = await OpenPayLinkAsync(user.Email);
        var payment = Fake.Simulate(payPage, FakeCheckoutOutcome.Paid).ToArray();
        // The notice is stored right after the estimate said "nothing was paid".
        _hook.DeliverDuring(nameof(IBillingStore.AddWithdrawalAsync), DeliverAsync, payment);

        await PostOkAsync(Withdraw, new { confirm = true }, session.AccessToken);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(db.SubscriptionPayments, Token)))
            .ShouldHaveSingleItem("the pay link's payment is recorded");
        var refunds = await RefundsAsync(row.Id);
        refunds.Count.ShouldBe(1, "the money paid for the withdrawn contract must be refunded");
        refunds[0].Amount.ShouldBe(paid.AmountGross, "refunded in full");
        row.Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("no plan after the withdrawal");
        (await DbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.WithdrawalRequests, Token)))
            .Status.ShouldBe(WithdrawalStatus.Refunded);
    }

    [Fact]
    public async Task R06b_Withdrawal_WithARenewalPaidInTheMiddle_KeepsTheWebhooksPeriod()
    {
        await StartRaceAsync();
        var (user, session, _, newEnd, paid) = await RenewedAtProviderAsync("proYearly");
        _hook.DeliverDuring(nameof(IPaymentGateway.RefundAsync), DeliverAsync, paid);

        await PostOkAsync(Withdraw, new { confirm = true }, session.AccessToken);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("no plan after the withdrawal");
        row.CurrentPeriodEnd!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the period the webhook stored must not be overwritten");
    }

    [Fact]
    public async Task R07_RefundThatEndsAccess_WithARenewalPaidInTheMiddle_KeepsTheWebhooksPeriod()
    {
        await StartRaceAsync();
        var (user, _, _, newEnd, paid) = await RenewedAtProviderAsync("proYearly");
        var admin = await AdminAsync();
        var payment = await DbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.SubscriptionPayments, Token));
        // Right after the action's first read of the subscription row.
        _hook.DeliverDuring(nameof(IBillingStore.GetSubscriptionAsync), DeliverAsync, paid);

        using var response = await App.PostAsync(
            $"/api/v1/admin/users/{user.Id}/refunds",
            new { paymentId = payment.Id, kind = "goodwill", reason = "Goodwill.", endAccess = true },
            admin.AccessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.Ended);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("the refund ended the access");
        row.CurrentPeriodEnd!.Value.ShouldBe(newEnd, TimeSpan.FromSeconds(1), "the period the webhook stored must not be overwritten");
    }

    [Fact]
    public async Task R11_CheckoutCleanUpOfALapsedTrial_WhileItsPayLinkIsPaid_KeepsThePaidYear()
    {
        await StartRaceAsync();
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        var payPage = await OpenPayLinkAsync(user.Email);
        App.Clock.Advance(TimeSpan.FromDays(8)); // the trial is over, the billing job has not run
        var payment = Fake.Simulate(payPage, FakeCheckoutOutcome.Paid).ToArray();
        // The clean-up reads the initial payment to decide that the trial lapsed unpaid.
        _hook.DeliverDuring(nameof(IBillingStore.FindInitialPaymentAsync), DeliverAsync, payment);

        using var response = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);
        var answer = await response.Content.ReadAsStringAsync(Token);
        await _hook.FinishAsync();

        var row = await StoredSubscriptionAsync(user.Id);
        row.Status.ShouldBe(SubscriptionStatus.Active, "the paid year must not be overwritten as Ended; the checkout answered " + (int)response.StatusCode);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("the paid plan");
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, answer);
        answer.ShouldContain("subscription-exists");
    }

    /// <summary>Opens the pay link of the prepaid trial from the confirmation e-mail; returns the provider checkout id.</summary>
    private async Task<string> OpenPayLinkAsync(string email)
    {
        var mail = MailTo(email).Single(m => m.Contains("/billing/renew", StringComparison.Ordinal));
        using var response = await App.SendAsync(HttpMethod.Get, PayLink().Match(mail).Groups["path"].Value);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync(Token));
        var location = response.Headers.Location!;
        return System.Web.HttpUtility.ParseQueryString(location.Query)["session_id"].ShouldNotBeNull(location.ToString());
    }
}
