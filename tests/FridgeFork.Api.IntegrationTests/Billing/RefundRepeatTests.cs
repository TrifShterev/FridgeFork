using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// An admin refund that is sent again never pays twice: whatever the provider's events did meanwhile, wherever the first
/// request stopped, and also when only the answer to the browser was lost (<c>requestId</c>). The numbers are those of the
/// tests in the design of the small gaps of the billing-row-races round (1 to 5, 10, 11).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class RefundRepeatTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private readonly Fault _fault = new();
    private readonly Interleave _hook = new();

    private sealed record Subscriber(TestUser User, ApiSession Session, ApiSession Admin, SubscriptionPayment Payment, int Mails);

    private Task StartFaultsAsync() => StartBillingAsync(configureServices: BillingFaults.Wire(_fault, _hook));

    private async Task<Subscriber> SubscriberAsync(ApiSession? admin = null)
    {
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly");
        var row = await StoredSubscriptionAsync(user.Id);
        var payment = await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(p => p.SubscriptionId == row.Id, Token));
        return new Subscriber(user, session, admin ?? await AdminAsync(), payment, MailTo(user.Email).Count());
    }

    private static object Body(
        Subscriber s, decimal? amount = null, bool endAccess = false, Guid? requestId = null, string kind = "goodwill") =>
        new { paymentId = s.Payment.Id, kind, amount, reason = "Goodwill.", endAccess, requestId };

    private Task<HttpResponseMessage> PostRefundAsync(Subscriber s, object body) =>
        App.PostAsync($"/api/v1/admin/users/{s.User.Id}/refunds", body, s.Admin.AccessToken);

    private async Task<JsonElement> RefundOkAsync(Subscriber s, object body)
    {
        using var response = await PostRefundAsync(s, body);
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static Guid IdOf(JsonElement response) => response.GetProperty("refund").GetProperty("refund").GetProperty("id").GetGuid();

    /// <summary>The provider makes the refund; its answer never arrives.</summary>
    private async Task LoseTheAnswerAsync(Subscriber s, object body)
    {
        _hook.After(nameof(IPaymentGateway.RefundAsync), () => throw new PaymentProviderUnreachableException());
        using var lost = await PostRefundAsync(s, body);
        _hook.Fired.ShouldBeTrue();
        await lost.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
    }

    private async Task<Refund> OnlyRefundAsync() => await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(Token));

    private Task<List<Refund>> AllRefundsAsync() => DbAsync(db => db.Refunds.AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(Token));

    private async Task<IReadOnlyList<GatewayRefund>> AtProviderAsync(Subscriber s) =>
        await Fake.ListRefundsAsync(s.Payment.ProviderPaymentRef!, Token);

    private async Task<decimal> RefundedAsync(Subscriber s) =>
        await DbAsync(db => db.SubscriptionPayments.AsNoTracking().Where(p => p.Id == s.Payment.Id).Select(p => p.RefundedAmount).SingleAsync(Token));

    /// <summary>The provider's <c>refund.updated</c> for the payment: the stored row gets its provider id and status.</summary>
    private async Task DeliverRefundEventAsync(Subscriber s)
    {
        var made = (await AtProviderAsync(s))[^1];
        await ShouldSucceedAsync(Fake.CreateDelivery(
            "evt_test_" + Guid.NewGuid().ToString("N"), "refund.updated", made.ProviderRefundId, s.Payment.ProviderPaymentRef));
        var stored = await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(r => r.Id == made.RefundId, Token));
        stored.Status.ShouldBe(RefundStatus.Succeeded, "set up: the event confirmed the row");
        stored.ProviderRefundId.ShouldBe(made.ProviderRefundId);
    }

    private async Task ShouldBeOneRefundAsync(Subscriber s, decimal amount, int audits = 1)
    {
        var stored = await OnlyRefundAsync();
        stored.Amount.ShouldBe(amount);
        stored.Status.ShouldBe(RefundStatus.Succeeded);
        (await AtProviderAsync(s)).ShouldHaveSingleItem("one refund at the provider").Amount.ShouldBe(amount);
        (await RefundedAsync(s)).ShouldBe(amount);
        MailTo(s.User.Email).Count().ShouldBe(s.Mails + 1, "one e-mail about the refund");
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(audits);
    }

    private async Task ShouldHaveNoAccessAsync(Subscriber s)
    {
        (await StoredSubscriptionAsync(s.User.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
        (await HasPaidRoleAsync(s.User.Id)).ShouldBeFalse("the refund ended the access");
        using var refresh = await App.RefreshAsync(s.Session.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "every session has ended");
    }

    // ---------------------------------------------------------------- 1 and 2: the event arrives before the repeat

    [Fact]
    public async Task T01_APartialRefund_WhoseAnswerWasLost_AndThatTheEventConfirmed_IsFinishedByTheRepeat_OnlyOnce()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount = 5m, reason = "Goodwill.", endAccess = false };
        await LoseTheAnswerAsync(s, body);
        await DeliverRefundEventAsync(s);
        var first = await OnlyRefundAsync();

        var answer = await RefundOkAsync(s, body);

        IdOf(answer).ShouldBe(first.Id);
        answer.GetProperty("remaining").GetDecimal().ShouldBe(s.Payment.AmountGross - 5m);
        await ShouldBeOneRefundAsync(s, 5m);

        // Answered and audited now: the same request is a new, deliberate refund.
        var second = await RefundOkAsync(s, body);

        IdOf(second).ShouldNotBe(first.Id);
        (await AllRefundsAsync()).Count.ShouldBe(2);
        (await AtProviderAsync(s)).Count.ShouldBe(2);
        (await RefundedAsync(s)).ShouldBe(10m);
        MailTo(s.User.Email).Count().ShouldBe(s.Mails + 2);
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T02_AFullRefund_WhoseAnswerWasLost_AndThatTheEventConfirmed_IsFinishedByTheRepeat(bool endAccess)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount = (decimal?)null, reason = "Goodwill.", endAccess };
        await LoseTheAnswerAsync(s, body);
        await DeliverRefundEventAsync(s);

        var answer = await RefundOkAsync(s, body);

        answer.GetProperty("accessEnded").GetBoolean().ShouldBe(endAccess);
        answer.GetProperty("remaining").GetDecimal().ShouldBe(0m);
        await ShouldBeOneRefundAsync(s, s.Payment.AmountGross);
        if (endAccess)
        {
            await ShouldHaveNoAccessAsync(s);
        }
        else
        {
            (await HasPaidRoleAsync(s.User.Id)).ShouldBeTrue();
        }
    }

    // ---------------------------------------------------------------- 3: the refund was made, the end of the access failed

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T03_ARefundMade_WhoseEndOfAccessFailed_IsFinishedByTheRepeat_WithoutASecondRefund(bool wholeRemaining)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var amount = wholeRemaining ? (decimal?)null : 5m;
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount, reason = "Goodwill.", endAccess = true };
        _fault.ArmOnce(nameof(IPaymentGateway.CancelNowAsync), () => new PaymentProviderException("cancel failed (test)"));

        using (var failed = await PostRefundAsync(s, body))
        {
            await failed.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        }

        _fault.Fired.ShouldBe(1);
        (await OnlyRefundAsync()).Status.ShouldBe(RefundStatus.Succeeded, "set up: the money went back");
        (await StoredSubscriptionAsync(s.User.Id)).Status.ShouldBe(SubscriptionStatus.Active, "set up: still running");

        var answer = await RefundOkAsync(s, body);

        answer.GetProperty("accessEnded").GetBoolean().ShouldBeTrue();
        await ShouldBeOneRefundAsync(s, amount ?? s.Payment.AmountGross);
        await ShouldHaveNoAccessAsync(s);
    }

    [Fact]
    public async Task ARepeatAfterTheProvidersDeletedEventEndedTheRow_SaysThatTheAccessEnded_AndEndsTheSessions()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount = 5m, reason = "Goodwill.", endAccess = true };
        await CancelledAtProviderButUnansweredAsync(s, body);

        var answer = await RefundOkAsync(s, body);

        answer.GetProperty("accessEnded").GetBoolean().ShouldBeTrue();
        await ShouldBeOneRefundAsync(s, 5m);
        await ShouldHaveNoAccessAsync(s);
    }

    [Fact]
    public async Task ARepeatAfterTheCustomerBoughtANewPlan_LeavesThatPlan()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount = 5m, reason = "Goodwill.", endAccess = true };
        await CancelledAtProviderButUnansweredAsync(s, body);
        var old = await StoredSubscriptionAsync(s.User.Id);
        var again = await App.LoginAsync(s.User);
        await BuyAsync(again.AccessToken, "premiumYearly");
        var mails = MailTo(s.User.Email).Count();

        var answer = await RefundOkAsync(s, body);

        IdOf(answer).ShouldBe((await OnlyRefundAsync()).Id);
        (await AtProviderAsync(s)).ShouldHaveSingleItem();
        var rows = await DbAsync(db => db.Subscriptions.AsNoTracking().Where(x => x.UserId == s.User.Id).ToListAsync(Token));
        rows.Single(x => x.Id == old.Id).Status.ShouldBe(SubscriptionStatus.Ended);
        rows.Single(x => x.Id != old.Id).Status.ShouldBe(SubscriptionStatus.Active, "the new plan stays");
        (await HasPaidRoleAsync(s.User.Id)).ShouldBeTrue("the new plan stays");
        MailTo(s.User.Email).Count().ShouldBe(mails + 1, "the refund e-mail");
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(1);
    }

    /// <summary>The refund and the cancellation happen at the provider, the row is ended by the provider's event only.</summary>
    private async Task CancelledAtProviderButUnansweredAsync(Subscriber s, object body)
    {
        var row = await StoredSubscriptionAsync(s.User.Id);
        _hook.After(nameof(IPaymentGateway.CancelNowAsync), () => throw new PaymentProviderUnreachableException());
        using (var lost = await PostRefundAsync(s, body))
        {
            await lost.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        }

        _hook.Fired.ShouldBeTrue();
        await ShouldSucceedAsync(Fake.CreateDelivery(
            "evt_test_" + Guid.NewGuid().ToString("N"), "customer.subscription.deleted", row.ProviderSubscriptionId));
        (await StoredSubscriptionAsync(s.User.Id)).Status.ShouldBe(SubscriptionStatus.Ended, "set up: the event ended the row");
    }

    // ---------------------------------------------------------------- 4: "all that is left" with something left

    [Fact]
    public async Task T04_NoAmount_AfterALostRefundOfTheSameAmountAsTheRest_RefundsTheRest()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        // An answered refund first, so that what is left splits into two equal halves.
        var odd = s.Payment.AmountGross % 0.02m == 0m ? 10.00m : 9.99m;
        var half = (s.Payment.AmountGross - odd) / 2m;
        decimal.Round(half, 2).ShouldBe(half, "set up: two equal halves");
        await RefundOkAsync(s, Body(s, odd));
        await LoseTheAnswerAsync(s, Body(s, half));
        var lost = (await AllRefundsAsync()).Single(r => r.Status == RefundStatus.Pending);

        var answer = await RefundOkAsync(s, Body(s));

        IdOf(answer).ShouldNotBe(lost.Id, "a new refund of the rest");
        answer.GetProperty("remaining").GetDecimal().ShouldBe(0m);
        var rows = await AllRefundsAsync();
        rows.Count.ShouldBe(3);
        rows.Sum(r => r.Amount).ShouldBe(s.Payment.AmountGross);
        (await AtProviderAsync(s)).Sum(r => r.Amount).ShouldBe(s.Payment.AmountGross, "the payment is refunded in full");
    }

    // ---------------------------------------------------------------- 5: what is never taken

    [Theory]
    [InlineData(29, 1)]
    [InlineData(31, 2)]
    public async Task T05_ARefundWithoutItsAuditRow_IsTakenForThirtyDays(int ageInDays, int refunds)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = new { paymentId = s.Payment.Id, kind = "goodwill", amount = 5m, reason = "Goodwill.", endAccess = true };
        _fault.ArmOnce(nameof(IPaymentGateway.CancelNowAsync), () => new PaymentProviderException("cancel failed (test)"));
        using (var failed = await PostRefundAsync(s, body))
        {
            failed.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        }

        var first = await OnlyRefundAsync();
        var created = App.Clock.GetUtcNow().UtcDateTime.AddDays(-ageInDays);
        await DbAsync(db => db.Refunds.Where(r => r.Id == first.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.CreatedAt, created), Token));

        var answer = await RefundOkAsync(s, body);

        (IdOf(answer) == first.Id).ShouldBe(refunds == 1);
        (await AllRefundsAsync()).Count.ShouldBe(refunds);
        (await AtProviderAsync(s)).Count.ShouldBe(refunds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T05_ARefundMadeAtTheProvider_IsNeverTaken(bool wholePayment)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var amount = wholePayment ? s.Payment.AmountGross : 5m;
        await Fake.RefundAsync(s.Payment.ProviderPaymentRef!, amount, s.Payment.Currency, Guid.NewGuid(), Token);
        await ShouldSucceedAsync(Fake.CreateDelivery(
            "evt_test_external", "refund.updated", (await AtProviderAsync(s))[0].ProviderRefundId, s.Payment.ProviderPaymentRef));
        var external = await OnlyRefundAsync();
        external.InitiatedBy.ShouldBeNull("set up: not an admin's refund");

        using var response = await PostRefundAsync(s, Body(s, wholePayment ? null : amount));

        if (wholePayment)
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            problem.GetProperty("code").GetString().ShouldBe("refund-exceeds-remaining");
            (await AtProviderAsync(s)).Count.ShouldBe(1);
        }
        else
        {
            IdOf(await JsonOfAsync(response, HttpStatusCode.Created)).ShouldNotBe(external.Id);
            (await AtProviderAsync(s)).Count.ShouldBe(2);
        }
    }

    [Fact]
    public async Task T05_AWithdrawalsRefund_IsNeverTaken()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        using (var withdrawn = await App.PostAsync(Withdraw, new { confirm = true }, s.Session.AccessToken))
        {
            await JsonOfAsync(withdrawn);
        }

        (await OnlyRefundAsync()).Kind.ShouldBe(RefundKind.Withdrawal);

        using var response = await PostRefundAsync(s, Body(s));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("refund-exceeds-remaining");
        (await AtProviderAsync(s)).Count.ShouldBe(1);
        (await App.AuditAsync("billing.refund-issued")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- 10: the answer to the browser was lost

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task T10_TheSameRequestIdAfterAFinishedRefund_AnswersThatRefund_AndAnotherIdMakesASecondOne(bool wholeRemaining, bool endAccess)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var amount = wholeRemaining ? (decimal?)null : 5m;
        var requestId = Guid.NewGuid();
        var body = Body(s, amount, endAccess, requestId);
        var first = await RefundOkAsync(s, body); // its answer "never reached the browser"
        IdOf(first).ShouldBe(requestId, "the request id is the refund's id");

        var again = await RefundOkAsync(s, body);

        IdOf(again).ShouldBe(requestId);
        again.GetProperty("remaining").GetDecimal().ShouldBe(first.GetProperty("remaining").GetDecimal());
        await ShouldBeOneRefundAsync(s, amount ?? s.Payment.AmountGross);

        if (!wholeRemaining)
        {
            var other = Guid.NewGuid();
            IdOf(await RefundOkAsync(s, Body(s, amount, endAccess, other))).ShouldBe(other);
            (await AtProviderAsync(s)).Count.ShouldBe(2, "another id is another refund");
            (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(2);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARepeatWithANewRequestId_WhileAnEqualRefundIsUnanswered_FinishesThatRefund(bool eventArrived)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var firstId = Guid.NewGuid();
        await LoseTheAnswerAsync(s, Body(s, 5m, requestId: firstId));
        if (eventArrived)
        {
            await DeliverRefundEventAsync(s);
        }

        var answer = await RefundOkAsync(s, Body(s, 5m, requestId: Guid.NewGuid()));

        IdOf(answer).ShouldBe(firstId);
        await ShouldBeOneRefundAsync(s, 5m);
    }

    [Fact]
    public async Task AnEmptyRequestId_Is400()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();

        using var response = await PostRefundAsync(s, Body(s, 5m, requestId: Guid.Empty));

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("requestId");
        (await AllRefundsAsync()).ShouldBeEmpty();
        (await AtProviderAsync(s)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- 11: after a refused try, and ids that count as none

    [Fact]
    public async Task T11_TheSameRequestIdAfterARefusedRefund_MakesANewOne_WithAnIdOfItsOwn()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var requestId = Guid.NewGuid();
        await RefuseAsync(s, Body(s, 5m, requestId: requestId));

        var answer = await RefundOkAsync(s, Body(s, 5m, requestId: requestId));

        IdOf(answer).ShouldNotBe(requestId);
        var rows = await AllRefundsAsync();
        rows.Count.ShouldBe(2);
        rows.Single(r => r.Id == requestId).Status.ShouldBe(RefundStatus.Failed);
        rows.Single(r => r.Id != requestId).Status.ShouldBe(RefundStatus.Succeeded);
        (await AtProviderAsync(s)).ShouldHaveSingleItem().Amount.ShouldBe(5m);
    }

    /// <summary>
    /// The web keeps the request id over every error. Refused tries, then a try that worked but whose answer never reached the
    /// browser, then the same body once more: the request id leads to the refund that replaced the failed ones.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AfterRefusedTries_TheSameRequestIdStillNeverRefundsTwice(int refusals)
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = Body(s, 5m, requestId: Guid.NewGuid());
        for (var refused = 1; refused <= refusals; refused++)
        {
            await RefuseAsync(s, body, refused);
        }

        var made = await RefundOkAsync(s, body); // its answer "never reached the browser"

        var again = await RefundOkAsync(s, body);

        (await AtProviderAsync(s)).ShouldHaveSingleItem("a repeat never refunds twice").Amount.ShouldBe(5m);
        IdOf(again).ShouldBe(IdOf(made));
        var rows = await AllRefundsAsync();
        rows.Count.ShouldBe(refusals + 1);
        rows.Single(r => r.Status == RefundStatus.Succeeded).Id.ShouldBe(IdOf(made));
        (await RefundedAsync(s)).ShouldBe(5m);
        MailTo(s.User.Email).Count().ShouldBe(s.Mails + 1, "one e-mail about the refund");
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ARefusedTry_ThenALostProviderAnswer_ThenTheSameRequestId_RefundsOnce()
    {
        await StartFaultsAsync();
        var s = await SubscriberAsync();
        var body = Body(s, 5m, requestId: Guid.NewGuid());
        await RefuseAsync(s, body);
        await LoseTheAnswerAsync(s, body);
        var waiting = (await AllRefundsAsync()).Single(r => r.Status == RefundStatus.Pending);

        var answer = await RefundOkAsync(s, body);

        IdOf(answer).ShouldBe(waiting.Id, "the same idempotency key");
        (await AtProviderAsync(s)).ShouldHaveSingleItem("a repeat never refunds twice").Amount.ShouldBe(5m);
        (await AllRefundsAsync()).Count.ShouldBe(2);
        (await RefundedAsync(s)).ShouldBe(5m);
        MailTo(s.User.Email).Count().ShouldBe(s.Mails + 1);
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(1);
    }

    /// <summary>The provider refuses the try; <paramref name="failedSoFar"/> counts the failed rows after it.</summary>
    private async Task RefuseAsync(Subscriber s, object body, int failedSoFar = 1)
    {
        _fault.ArmOnce(nameof(IPaymentGateway.RefundAsync), () => new PaymentProviderException("refused (test)"));
        using var refused = await PostRefundAsync(s, body);
        await refused.ShouldBeProblemAsync(HttpStatusCode.BadGateway, "payment-provider-error");
        var rows = await AllRefundsAsync();
        rows.Count.ShouldBe(failedSoFar);
        rows.ShouldAllBe(r => r.Status == RefundStatus.Failed);
    }

    [Theory]
    [InlineData("payment")]
    [InlineData("kind")]
    [InlineData("amount")]
    public async Task T11_AnIdOfARefundWithAnotherPaymentKindOrAmount_IsIgnored(string differs)
    {
        await StartFaultsAsync();
        var first = await SubscriberAsync();
        var requestId = Guid.NewGuid();
        await RefundOkAsync(first, Body(first, 5m, requestId: requestId));
        var second = differs == "payment" ? await SubscriberAsync(first.Admin) : first;

        var answer = await RefundOkAsync(second, Body(
            second, differs == "amount" ? 6m : 5m, requestId: requestId, kind: differs == "kind" ? "serviceDefect" : "goodwill"));

        IdOf(answer).ShouldNotBe(requestId, "the other refund is never shown");
        answer.GetProperty("refund").GetProperty("refund").GetProperty("amount").GetDecimal().ShouldBe(differs == "amount" ? 6m : 5m);
        var rows = await AllRefundsAsync();
        rows.Count.ShouldBe(2);
        rows.Single(r => r.Id == IdOf(answer)).PaymentId.ShouldBe(second.Payment.Id);
        rows.Single(r => r.Id == requestId).PaymentId.ShouldBe(first.Payment.Id);
    }
}
