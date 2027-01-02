using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>After the deletion: withdrawal, restore, late provider events, and the job step that catches what was missed.</summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class DeletedAccountAftermathTests(SqlServerFixture database) : DeletedAccountTestBase(database)
{
    private const string Job = "deleted-account-renewals";

    [Fact]
    public async Task AfterTheDeletion_ThePublicFormOnDayThree_RefundsInFull()
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync();
        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));
        App.Clock.Advance(TimeSpan.FromDays(3));

        using var response = await App.PostAsync(
            "/api/v1/withdrawals",
            new { name = "A Buyer", email = user.Email, contractRef = row.Id.ToString("D"), turnstileToken = TestApp.TurnstileToken });

        _ = await JsonOfAsync(response, HttpStatusCode.Accepted);
        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.Withdrawn);
        var paid = (await MoneyAsync(row.Id)).ShouldHaveSingleItem();
        paid.Refunded.ShouldBe(paid.Gross);
        (await RefundsAsync(row.Id)).ShouldHaveSingleItem().Amount.ShouldBe(paid.Gross);
    }

    [Fact]
    public async Task ARestoredAccount_KeepsThePlanToThePeriodEnd_AndCanResume()
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync();
        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        await RestoreAsync(user.Id);
        var again = await App.LoginAsync(user);

        var subscription = (await SubscriptionOfAsync(again.AccessToken)).GetProperty("subscription");
        subscription.GetProperty("status").GetString().ShouldBe("cancelAtPeriodEnd");
        subscription.GetProperty("canResume").GetBoolean().ShouldBeTrue();
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue();
        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(row.CurrentPeriodEnd);
        (await ProviderAsync(row)).CancelAtPeriodEnd.ShouldBeTrue("a restore does not turn the renewal back on");

        using var resume = await App.PostAsync("/api/v1/me/subscription/resume", new { }, again.AccessToken);

        _ = await JsonOfAsync(resume);
        (await ProviderAsync(row)).CancelAtPeriodEnd.ShouldBeFalse();
        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.Active);
    }

    [Fact]
    public async Task AnAccountRestoredAfterThePeriodEnded_IsFree()
    {
        await StartDeletionAsync();
        var (user, session, _, _) = await CustomerAsync();
        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));
        // The period is over: moved in the database, because tokens of a clock moved ahead are not accepted yet.
        var yesterday = App.Clock.GetUtcNow().UtcDateTime.AddDays(-1);
        await DbAsync(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ProExpiresAt, yesterday), Token));
        await DbAsync(db => db.Subscriptions.Where(s => s.UserId == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentPeriodEnd, yesterday), Token));

        await RestoreAsync(user.Id);
        var again = await App.LoginAsync(user);

        using var me = await App.GetAsync(Me, again.AccessToken);
        var json = await JsonOfAsync(me);
        json.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["User"]);
    }

    [Fact]
    public async Task TheProvidersDeletedEvent_AfterAnErase_IsAccepted()
    {
        await StartDeletionAsync();
        var (user, session, checkoutId, row) = await CustomerAsync();
        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));
        await ShouldBeNoContentAsync(await EraseAsync(user.Id, await SuperAdminAsync()));

        foreach (var delivery in Fake.Simulate(checkoutId, FakeCheckoutOutcome.End))
        {
            await ShouldSucceedAsync(delivery);
        }

        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.Ended);
    }

    [Fact]
    public async Task TheJob_StopsWhatTheDeletionsMissed_AndOneFailureDoesNotStopTheRest()
    {
        await StartDeletionAsync(extra: new() { ["Billing:Jobs:Enabled"] = "true" });
        var (softDeleted, _, _, softRow) = await CustomerAsync();
        var (_, _, _, erasedRow) = await CustomerAsync("proYearly");
        var (_, _, _, liveRow) = await CustomerAsync();
        await SoftDeleteInDbAsync(softDeleted.Id);
        // An erased account: its row points at nobody.
        await DbAsync(db => db.Subscriptions.Where(s => s.Id == erasedRow.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UserId, Guid.NewGuid()), Token));
        // A payment page that was open during the deletion and is paid after it.
        var (late, lateSession) = await ConsumerAsync();
        var checkoutId = await StartCheckoutAsync(lateSession.AccessToken, "proMonthly", "autoRenew");
        await ShouldBeNoContentAsync(await DeleteOwnAsync(late, lateSession));
        foreach (var delivery in await PurchaseEventsAsync(checkoutId))
        {
            await ShouldSucceedAsync(delivery);
        }

        var lateRow = await StoredSubscriptionAsync(late.Id);
        (await ProviderAsync(lateRow)).CancelAtPeriodEnd.ShouldBeFalse("set-up: it renews");
        var mails = App.Emails.Sent.Count;
        CancelAtPeriodEndFault.ArmOnce(nameof(IPaymentGateway.CancelAtPeriodEndAsync), () => new PaymentProviderUnreachableException());

        (await RunJobAsync()).ShouldBe((2, 1), "one row fails, the two after it are still stopped");
        (await RunJobAsync()).ShouldBe((1, 0), "the failed row is retried");
        (await RunJobAsync()).ShouldBe((0, 0), "nothing is left");

        foreach (var id in new[] { softRow.Id, erasedRow.Id, lateRow.Id })
        {
            var row = await RowAsync(id);
            row.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
            (await ProviderAsync(row)).CancelAtPeriodEnd.ShouldBeTrue();
        }

        (await ProviderAsync(liveRow)).CancelAtPeriodEnd.ShouldBeFalse("a live account is not touched");
        (await RowAsync(liveRow.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        var audits = await StopAuditsAsync();
        audits.Count.ShouldBe(3);
        audits.ShouldAllBe(a => a.ActorId == null);
        App.Emails.Sent.Count.ShouldBe(mails, "the job sends no e-mail");
    }

    [Fact]
    public async Task TheStoreQuery_PicksRenewingPlansOfDeletedAccounts_ByPeriodEnd()
    {
        await StartDeletionAsync();
        var (live, _) = await ConsumerAsync();
        var (deleted, _) = await ConsumerAsync();
        await SoftDeleteInDbAsync(deleted.Id);
        var organizationId = await App.CreateOrganizationAsync();
        var now = App.Clock.GetUtcNow().UtcDateTime;
        var erased = Guid.NewGuid();

        Subscription Row(int? endsInDays, Guid? userId = null, SubscriptionStatus status = SubscriptionStatus.Active, Action<Subscription>? change = null)
        {
            var row = new Subscription
            {
                Id = Guid.NewGuid(),
                UserId = userId ?? erased,
                Provider = PaymentProvider.Fake,
                ProviderCheckoutId = "cs_seed_" + Guid.NewGuid().ToString("N"),
                ProviderSubscriptionId = "sub_seed_" + Guid.NewGuid().ToString("N"),
                RenewalMode = RenewalMode.AutoRenew,
                PaymentMethodType = PaymentMethodType.Card,
                Tier = BillingTier.Pro,
                Period = BillingPeriod.Monthly,
                Status = status,
                ContractConcludedAt = now,
                ServiceStartsAt = now,
                CurrentPeriodEnd = endsInDays is { } days ? now.AddDays(days) : null,
            };
            change?.Invoke(row);
            return row;
        }

        Subscription[] picked =
        [
            Row(1, deleted.Id),
            Row(2, status: SubscriptionStatus.Trialing),
            Row(3, status: SubscriptionStatus.PendingStart),
            Row(4, status: SubscriptionStatus.CancelAtPeriodEnd, change: r => r.PaymentFailedAt = now),
            Row(null),
        ];
        Subscription[] others =
        [
            Row(0, live.Id),
            Row(0, status: SubscriptionStatus.CancelAtPeriodEnd),
            Row(0, status: SubscriptionStatus.Ended),
            Row(0, status: SubscriptionStatus.Withdrawn),
            Row(0, change: r => r.Provider = PaymentProvider.Stripe),
            Row(0, change: r => r.RenewalMode = RenewalMode.Prepaid),
            Row(0, change: r => r.ProviderSubscriptionId = null),
            Row(0, change: r => r.OrganizationId = organizationId),
        ];
        await using (var db = Database.CreateDbContext())
        {
            db.Subscriptions.AddRange(picked.Reverse().Concat(others));
            await db.SaveChangesAsync(Token);
        }

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IBillingStore>();

        var all = await store.ListRenewingOfDeletedAccountsAsync(PaymentProvider.Fake, 100, Token);
        var first = await store.ListRenewingOfDeletedAccountsAsync(PaymentProvider.Fake, 2, Token);

        all.Select(s => s.Id).ShouldBe(picked.Select(s => s.Id));
        first.Select(s => s.Id).ShouldBe(picked.Take(2).Select(s => s.Id));
    }

    private async Task RestoreAsync(Guid userId)
    {
        var superAdmin = await SuperAdminAsync();
        using var response = await App.PostAsync(AdminUser(userId) + "/restore", new { }, superAdmin.AccessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Runs the scheduled billing job and returns the counts of the deleted-account step.</summary>
    private async Task<(int Processed, int Failed)> RunJobAsync()
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/billing", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });
        var text = await response.Content.ReadAsStringAsync(Token);
        var step = JsonDocument.Parse(text).RootElement.GetProperty("steps").EnumerateArray()
            .SingleOrDefault(s => s.GetProperty("step").GetString() == Job);
        step.ValueKind.ShouldBe(JsonValueKind.Object, text);
        return (step.GetProperty("processed").GetInt32(), step.GetProperty("failed").GetInt32());
    }
}
