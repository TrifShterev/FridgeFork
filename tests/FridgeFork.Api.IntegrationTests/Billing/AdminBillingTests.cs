using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Admin billing: the user's records, defect / goodwill refunds, recorded withdrawals, and the GDPR erase.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AdminBillingTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static string BillingUrl(Guid id) => $"/api/v1/admin/users/{id}/billing";

    private static string RefundsUrl(Guid id) => $"/api/v1/admin/users/{id}/refunds";

    private async Task<(TestUser User, ApiSession Session, ApiSession Admin, Guid PaymentId, decimal Paid)> SubscriberAsync(string plan = "proYearly")
    {
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, plan);
        var admin = await AdminAsync();
        var payment = await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token));
        return (user, session, admin, payment.Id, payment.AmountGross);
    }

    [Fact]
    public async Task TheBillingView_ListsRecordsAndConsentEvidence_AndIsAudited()
    {
        await StartBillingAsync();
        var (user, _, admin, paymentId, paid) = await SubscriberAsync();

        using var response = await App.GetAsync(BillingUrl(user.Id), admin.AccessToken);

        var json = await JsonOfAsync(response);
        json.GetProperty("hasCurrentSubscription").GetBoolean().ShouldBeTrue();
        var payment = json.GetProperty("payments")[0];
        payment.GetProperty("payment").GetProperty("id").GetGuid().ShouldBe(paymentId);
        payment.GetProperty("remaining").GetDecimal().ShouldBe(paid);
        json.GetProperty("consents")[0].GetProperty("ticked").GetBoolean().ShouldBeTrue();
        (await App.AuditAsync("billing.viewed")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task AGuestOrAUser_CannotReadTheBillingView()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        using var guest = await App.GetAsync(BillingUrl(user.Id));
        using var self = await App.GetAsync(BillingUrl(user.Id), session.AccessToken);

        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task APartialDefectRefund_IsRecorded_Audited_AndMailed_AndAccessStays()
    {
        await StartBillingAsync();
        var (user, _, admin, paymentId, paid) = await SubscriberAsync();
        var mails = MailTo(user.Email).Count();

        using var response = await App.PostAsync(RefundsUrl(user.Id), new { paymentId, kind = "serviceDefect", amount = 5.00m, reason = "Recipes were offline for a week." }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var payment = await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token));
        payment.RefundedAmount.ShouldBe(5.00m);
        var refund = await DbAsync(db => db.Refunds.AsNoTracking().SingleAsync(Token));
        refund.Kind.ShouldBe(RefundKind.ServiceDefect);
        refund.Reason.ShouldBe("Recipes were offline for a week.");
        refund.InitiatedBy.ShouldNotBeNull();
        (await App.AuditAsync("billing.refund-issued")).Count.ShouldBe(1);
        MailTo(user.Email).Count().ShouldBe(mails + 1);
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        payment.AmountGross.ShouldBe(paid);
    }

    [Fact]
    public async Task ARefundWithoutAnAmount_RefundsTheWholeRemaining_AndEndAccessEndsTheSubscription()
    {
        await StartBillingAsync();
        var (user, _, admin, paymentId, paid) = await SubscriberAsync();

        using var response = await App.PostAsync(RefundsUrl(user.Id), new { paymentId, kind = "goodwill", reason = "Goodwill.", endAccess = true }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        (await DbAsync(db => db.SubscriptionPayments.AsNoTracking().SingleAsync(Token))).RefundedAmount.ShouldBe(paid);
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
    }

    [Fact]
    public async Task ARefundOverTheRemaining_Is409_WithTheRemainingAmount()
    {
        await StartBillingAsync();
        var (user, _, admin, paymentId, paid) = await SubscriberAsync();
        using (await App.PostAsync(RefundsUrl(user.Id), new { paymentId, kind = "serviceDefect", amount = 10.00m, reason = "First." }, admin.AccessToken)) { }

        using var response = await App.PostAsync(RefundsUrl(user.Id), new { paymentId, kind = "serviceDefect", amount = paid, reason = "Too much." }, admin.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("refund-exceeds-remaining");
        problem.GetProperty("remaining").GetDecimal().ShouldBe(paid - 10.00m);
    }

    [Fact]
    public async Task APaymentOfAnotherUser_Is404()
    {
        await StartBillingAsync();
        var (_, _, admin, paymentId, _) = await SubscriberAsync();
        var (other, _) = await ConsumerAsync();

        using var response = await App.PostAsync(RefundsUrl(other.Id), new { paymentId, kind = "goodwill", reason = "Wrong user." }, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync(Token));
        (await DbAsync(db => db.Refunds.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task ARefundNeedsAReason()
    {
        await StartBillingAsync();
        var (user, _, admin, paymentId, _) = await SubscriberAsync();

        using var response = await App.PostAsync(RefundsUrl(user.Id), new { paymentId, kind = "goodwill", reason = "" }, admin.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ARecordedWithdrawal_IsProcessedLikeTheOnlineOne_AndAudited()
    {
        await StartBillingAsync();
        var (user, _, admin, _, paid) = await SubscriberAsync();
        var subscription = await StoredSubscriptionAsync(user.Id);

        using var response = await App.PostAsync(
            "/api/v1/admin/withdrawals",
            new { receivedAt = DateTimeOffset.UtcNow.AddMinutes(-30), contractRef = subscription.Id.ToString("D"), name = "By Post", email = user.Email },
            admin.AccessToken);

        var json = await JsonOfAsync(response, HttpStatusCode.Created);
        json.GetProperty("status").GetString().ShouldBe("refunded");
        json.GetProperty("channel").GetString().ShouldBe("adminRecorded");
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse();
        (await RefundsAsync(subscription.Id)).Single().Amount.ShouldBe(paid);
        (await App.AuditAsync("billing.withdrawal-received")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task TheWithdrawalQueue_ShowsOnlyNoticesThatNeedAPerson()
    {
        await StartBillingAsync();
        var admin = await AdminAsync();
        using (var unmatched = await App.PostAsync("/api/v1/withdrawals", new { name = "N", email = "n@example.test", contractRef = Guid.NewGuid().ToString("D"), turnstileToken = TestApp.TurnstileToken })) { }

        using var response = await App.GetAsync("/api/v1/admin/withdrawals", admin.AccessToken);

        var json = await JsonOfAsync(response);
        json.GetProperty("totalCount").GetInt32().ShouldBe(1);
        json.GetProperty("items")[0].GetProperty("status").GetString().ShouldBe("unmatched");
    }

    [Fact]
    public async Task Erasing_AnAccount_AnonymisesTheEvidence_ButKeepsTheAccountingRows()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);
        using (await App.GetAsync("/api/v1/me/subscription", session.AccessToken)) { }
        await DbAsync(async db =>
        {
            var c = await db.ImmediateStartConsents.SingleAsync(x => x.UserId == user.Id, Token);
            c.Ip = "203.0.113.9";
            c.UserAgent = "Test Agent";
            await db.SaveChangesAsync(Token);
            return 0;
        });
        var superAdminUser = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<FridgeFork.Infrastructure.Persistence.ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(superAdminUser.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        var superAdmin = await App.LoginAdminAsync(superAdminUser);
        using (var delete = await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{user.Id}", bearer: superAdmin.AccessToken))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, await delete.Content.ReadAsStringAsync(Token));
        }

        using var erase = await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{user.Id}/permanent", bearer: superAdmin.AccessToken);

        erase.StatusCode.ShouldBe(HttpStatusCode.NoContent, await erase.Content.ReadAsStringAsync(Token));
        var consent = await DbAsync(db => db.ImmediateStartConsents.AsNoTracking().SingleAsync(Token));
        consent.Ip.ShouldBeNull();
        consent.UserAgent.ShouldBeNull();
        (await DbAsync(db => db.Subscriptions.CountAsync(Token))).ShouldBe(1, "accounting retention");
        (await DbAsync(db => db.SubscriptionPayments.CountAsync(Token))).ShouldBe(1);
    }
}
