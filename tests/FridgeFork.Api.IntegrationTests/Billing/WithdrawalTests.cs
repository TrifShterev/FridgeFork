using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The statutory withdrawal: the online function, the compensation gates, the public form and the late notice.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class WithdrawalTests(SqlServerFixture database) : BillingTestBase(database)
{
    [Fact]
    public async Task WithdrawingAPreTickedPurchase_RefundsInFull_RemovesTheRole_AndSendsBothEmails_Once()
    {
        await StartBillingAsync(CompensationOn().ToDictionary(p => p.Key, p => p.Key.EndsWith("StartNowDefaultTicked") ? "true" : p.Value));
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var subscription = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;
        App.Clock.Advance(TimeSpan.FromDays(3));

        using var preview = await App.GetAsync(Withdraw + "/preview", session.AccessToken);
        var previewJson = await JsonOfAsync(preview);
        previewJson.GetProperty("canWithdraw").GetBoolean().ShouldBeTrue();
        previewJson.GetProperty("compensationApplied").GetBoolean().ShouldBeFalse("pre-ticked: no deduction");
        previewJson.GetProperty("refundAmount").GetDecimal().ShouldBe(paid);

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var receipt = await JsonOfAsync(response);

        receipt.GetProperty("status").GetString().ShouldBe("refunded");
        receipt.GetProperty("refundAmount").GetDecimal().ShouldBe(paid);
        receipt.GetProperty("compensationAmount").GetDecimal().ShouldBe(0m);
        receipt.GetProperty("alreadyReceived").GetBoolean().ShouldBeFalse();
        receipt.GetProperty("ackSentAt").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBeNull();
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        var refunds = await RefundsAsync(subscription.Id);
        refunds.Count.ShouldBe(1);
        refunds[0].Amount.ShouldBe(paid);
        refunds[0].Kind.ShouldBe(RefundKind.Withdrawal);
        MailTo(user.Email).Count(m => m.Contains(subscription.Id.ToString("D"))).ShouldBeGreaterThanOrEqualTo(2, "confirmation + acknowledgement (and a refund notice)");
        (await App.AuditAsync("billing.withdrawal-received")).Count.ShouldBe(1);

        var mails = App.Emails.Sent.Count;
        using var second = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        (await JsonOfAsync(second)).GetProperty("alreadyReceived").GetBoolean().ShouldBeTrue();
        (await RefundsAsync(subscription.Id)).Count.ShouldBe(1, "no second refund");
        App.Emails.Sent.Count.ShouldBe(mails, "no second acknowledgement");
    }

    [Fact]
    public async Task WithdrawWithoutConfirm_IsRejected()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);

        using var response = await App.PostAsync(Withdraw, new { confirm = false }, session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ASelfTickedApprovedConsent_WithTheOptionOn_DeductsTheProportionateAmount()
    {
        await StartBillingAsync(CompensationOn());
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", startNow: true);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;
        App.Clock.Advance(TimeSpan.FromDays(3));

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var receipt = await JsonOfAsync(response);

        var compensation = receipt.GetProperty("compensationAmount").GetDecimal();
        var refund = receipt.GetProperty("refundAmount").GetDecimal();
        compensation.ShouldBeGreaterThan(0m);
        compensation.ShouldBeLessThan(paid / 10m, "3 days of a year");
        (compensation + refund).ShouldBe(paid);
        (await RefundsAsync(subscription.Id)).Single().Amount.ShouldBe(refund);
    }

    [Fact]
    public async Task ASelfTickedConsent_WithTheOptionOff_StillRefundsInFull()
    {
        await StartBillingAsync(new Dictionary<string, string?> { ["Billing:Withdrawal:StartNowDefaultTicked"] = "false" });
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", startNow: true);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;
        App.Clock.Advance(TimeSpan.FromDays(3));

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        (await JsonOfAsync(response)).GetProperty("refundAmount").GetDecimal().ShouldBe(paid);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task AFailedRefund_LeavesTheNoticeReceived_AndTheNextCallCompletesItWithoutARefundTwice()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;
        await CompleteAsync(checkoutId, "failNextRefund");

        using var first = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var firstReceipt = await JsonOfAsync(first);
        firstReceipt.GetProperty("status").GetString().ShouldBe("received");
        firstReceipt.GetProperty("refundDueBy").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);

        using var second = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var secondReceipt = await JsonOfAsync(second);

        secondReceipt.GetProperty("status").GetString().ShouldBe("refunded");
        secondReceipt.GetProperty("receivedAt").GetDateTimeOffset().ShouldBe(firstReceipt.GetProperty("receivedAt").GetDateTimeOffset(), "the original receipt time");
        var refunds = await RefundsAsync(subscription.Id);
        refunds.Where(r => r.Status != RefundStatus.Failed).Sum(r => r.Amount).ShouldBe(paid, "refunded once in total");
    }

    [Fact]
    public async Task AfterTheDeadline_TheWithdrawalIs409_WithdrawalPeriodOver()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        App.Clock.Advance(TimeSpan.FromDays(20));

        using var preview = await App.GetAsync(Withdraw + "/preview", session.AccessToken);
        var previewJson = await JsonOfAsync(preview);
        previewJson.GetProperty("canWithdraw").GetBoolean().ShouldBeFalse();
        previewJson.GetProperty("ineligibleCode").GetString().ShouldBe("withdrawal-period-over");

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("withdrawal-period-over");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task WithdrawingADeferredPurchase_IsNoPayment_AndJustEndsIt()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "premiumMonthly", startNow: false);

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);

        (await JsonOfAsync(response)).GetProperty("status").GetString().ShouldBe("noPayment");
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task WithdrawingADeferredPrepaidYear_BeforeItStarts_RefundsInFull()
    {
        await StartBillingAsync(CompensationOn());
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", "prepaid", startNow: false);
        var paid = (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).AmountGross;

        using var response = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        var receipt = await JsonOfAsync(response);

        receipt.GetProperty("refundAmount").GetDecimal().ShouldBe(paid);
        receipt.GetProperty("compensationAmount").GetDecimal().ShouldBe(0m);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
    }

    [Fact]
    public async Task ARenewedSubscription_CanNoLongerBeWithdrawn_AsAnInitialContract()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "premiumMonthly");
        await CompleteAsync(checkoutId, "renew");

        using var preview = await App.GetAsync(Withdraw + "/preview", session.AccessToken);

        var json = await JsonOfAsync(preview);
        json.GetProperty("canWithdraw").GetBoolean().ShouldBeFalse();
        json.GetProperty("ineligibleCode").GetString().ShouldBe("withdrawal-not-eligible");
    }

    // ---------------------------------------------------------------- the public form

    private Task<HttpResponseMessage> PublicFormAsync(string name, string email, string contractRef, string turnstile = TestApp.TurnstileToken) =>
        App.PostAsync("/api/v1/withdrawals", new { name, email, contractRef, turnstileToken = turnstile });

    [Fact]
    public async Task ThePublicForm_WithAMatchingReferenceAndEmail_ProcessesTheWithdrawal_AndMailsTheAccount()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var subscription = await StoredSubscriptionAsync(user.Id);

        using var response = await PublicFormAsync("A Buyer", user.Email, subscription.Id.ToString("D"));

        var json = await JsonOfAsync(response, HttpStatusCode.Accepted);
        json.GetProperty("receivedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await RefundsAsync(subscription.Id)).Count.ShouldBe(1);
        var withdrawal = await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token));
        withdrawal.Channel.ShouldBe(WithdrawalChannel.PublicForm);
        withdrawal.Status.ShouldBe(WithdrawalStatus.Refunded);
    }

    [Fact]
    public async Task ThePublicForm_WithAnUnknownReference_Is202_StoresItUnmatched_AndSendsNoEmail()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var mails = App.Emails.Sent.Count;

        using var response = await PublicFormAsync("Someone", user.Email, Guid.NewGuid().ToString("D"));

        await JsonOfAsync(response, HttpStatusCode.Accepted);
        App.Emails.Sent.Count.ShouldBe(mails, "nothing is sent for an unmatched notice: the answer never reveals a match");
        (await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token))).Status.ShouldBe(WithdrawalStatus.Unmatched);
        (await StatusAsync(session.AccessToken)).ShouldBe("active");
    }

    [Fact]
    public async Task ThePublicForm_WithTheRightReferenceButAnotherEmail_IsUnmatched()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        var subscription = await StoredSubscriptionAsync(user.Id);

        using var response = await PublicFormAsync("Intruder", "someone-else@example.test", subscription.Id.ToString("D"));

        await JsonOfAsync(response, HttpStatusCode.Accepted);
        (await StatusAsync(session.AccessToken)).ShouldBe("active");
        (await DbAsync(db => db.WithdrawalRequests.AsNoTracking().SingleAsync(Token))).Status.ShouldBe(WithdrawalStatus.Unmatched);
    }

    [Fact]
    public async Task ThePublicForm_WithAFailedTurnstile_Is400()
    {
        await StartBillingAsync(configureServices: services =>
        {
            services.RemoveAll<FridgeFork.Application.Abstractions.Auth.ITurnstileVerifier>();
            services.AddSingleton<FridgeFork.Application.Abstractions.Auth.ITurnstileVerifier>(new RejectingTurnstile());
        });

        using var response = await PublicFormAsync("A", "a@example.test", Guid.NewGuid().ToString("D"), turnstile: "not-a-valid-token");

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "turnstile-failed");
        (await DbAsync(db => db.WithdrawalRequests.CountAsync(Token))).ShouldBe(0);
    }
}

internal sealed class RejectingTurnstile : FridgeFork.Application.Abstractions.Auth.ITurnstileVerifier
{
    public Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken) => Task.FromResult(false);
}
