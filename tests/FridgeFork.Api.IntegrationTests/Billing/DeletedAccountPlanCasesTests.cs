using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>What a deletion does with a plan that is not simply running: failed payments, plans that are over, and the like.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class DeletedAccountPlanCasesTests(SqlServerFixture database) : DeletedAccountTestBase(database)
{
    [Theory]
    [InlineData("failure on the row")]
    [InlineData("past due at the provider only")]
    public async Task AFailedPayment_EndsThePlanAtOnce(string where)
    {
        await StartDeletionAsync();
        var (user, session, checkoutId, row) = await CustomerAsync();
        if (where == "failure on the row")
        {
            var failedAt = App.Clock.GetUtcNow().UtcDateTime;
            await DbAsync(db => db.Subscriptions.Where(s => s.Id == row.Id).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.PaymentFailedAt, failedAt).SetProperty(x => x.PaymentFailedInvoiceId, "in_open"), Token));
        }
        else
        {
            _ = Fake.Simulate(checkoutId, FakeCheckoutOutcome.PaymentFailed); // the webhooks are not delivered
            (await ProviderAsync(row)).Status.ShouldBe(ProviderSubscriptionStatus.PastDue, "set-up");
        }

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        await ShouldBeEndedAtOnceAsync(row);
        OffersWithdrawal(DeletionMails(user.Email).ShouldHaveSingleItem()).ShouldBeFalse();
    }

    [Fact]
    public async Task AFirstPaymentThatHasNotGoneThrough_EndsAtOnce_WithoutACancelAtThePeriodEnd()
    {
        await StartDeletionAsync();
        var (user, session) = await ConsumerAsync();
        await CompleteAsync(await StartCheckoutAsync(session.AccessToken, "proMonthly", "autoRenew"), "pending");
        var row = await StoredSubscriptionAsync(user.Id);
        (await ProviderAsync(row)).Status.ShouldBe(ProviderSubscriptionStatus.Incomplete, "set-up");
        CancelAtPeriodEndFault.Arm(nameof(IPaymentGateway.CancelAtPeriodEndAsync), () => new PaymentProviderException("refused (test)"));

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        await ShouldBeEndedAtOnceAsync(row);
    }

    [Fact]
    public async Task APlanThatIsOverAtTheProvider_IsEndedHere_WithoutACancelCall()
    {
        await StartDeletionAsync();
        var (user, session, checkoutId, row) = await CustomerAsync();
        _ = Fake.Simulate(checkoutId, FakeCheckoutOutcome.End); // the webhook is not delivered
        ForbidCancelCalls();

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        await ShouldBeEndedAtOnceAsync(row);
    }

    [Fact]
    public async Task APlanTheProviderDoesNotKnow_DoesNotBlockTheDeletion()
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync();
        await DbAsync(db => db.Subscriptions.Where(s => s.Id == row.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProviderSubscriptionId, "sub_unknown"), Token));

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        var after = await RowAsync(row.Id);
        after.Status.ShouldBe(SubscriptionStatus.Active, "the row stays as it is");
        after.CanceledAt.ShouldBeNull();
        (await StopAuditsAsync()).ShouldBeEmpty();
        DeletionMails(user.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task APlanTheCustomerCancelledBefore_IsNotCancelledAgain()
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync();
        using (var cancel = await App.PostAsync("/api/v1/me/subscription/cancel", new { }, session.AccessToken))
        {
            _ = await JsonOfAsync(cancel);
        }

        ForbidCancelCalls();

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        (await StopAuditsAsync()).ShouldBeEmpty();
        (await App.AuditAsync("billing.subscription-canceled")).ShouldHaveSingleItem();
        DeletionMails(user.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task TwoRunningPlans_AreBothStopped_WithOneEmailEach()
    {
        await StartDeletionAsync();
        var (user, session) = await ConsumerAsync();
        var first = await StartCheckoutAsync(session.AccessToken, "proMonthly", "autoRenew");
        var second = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew");
        await CompleteAsync(first);
        await CompleteAsync(second);
        var rows = await DbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.UserId == user.Id).ToListAsync(Token));
        rows.Count(r => r.Status == SubscriptionStatus.Active).ShouldBe(2, "set-up: both were paid side by side");

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        foreach (var row in rows)
        {
            await ShouldBeStoppedAtPeriodEndAsync(row, user.Id);
        }

        DeletionMails(user.Email).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APrepaidYearOrTrial_IsLeftAlone(bool trial)
    {
        await StartDeletionAsync();
        var (user, session) = await ConsumerAsync();
        await StartAndPayPrepaidAsync(session.AccessToken, trial);
        var row = await StoredSubscriptionAsync(user.Id);
        row.RenewalMode.ShouldBe(RenewalMode.Prepaid, "set-up");
        ForbidCancelCalls();

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        var after = await RowAsync(row.Id);
        after.Status.ShouldBe(row.Status);
        after.CanceledAt.ShouldBeNull();
        (await StopAuditsAsync()).ShouldBeEmpty();
        DeletionMails(user.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task ARepeatedAdminDelete_StopsAPlanThatStillRenews_WithoutAnEmail()
    {
        await StartDeletionAsync();
        var (user, _, _, row) = await CustomerAsync();
        var admin = await AdminAsync();
        await SoftDeleteInDbAsync(user.Id, admin.UserId);

        await ShouldBeNoContentAsync(await AdminDeleteAsync(user.Id, admin));

        await ShouldBeStoppedAtPeriodEndAsync(row, admin.UserId);
        DeletionMails(user.Email).ShouldBeEmpty();
    }

    /// <summary>
    /// The provider accepts the cancellation and then the customer lock is not granted (what the store throws after its wait).
    /// The deletion succeeds and the provider's event writes the row.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABusyCustomerLockAfterTheProviderAccepted_StillDeletes_AndTheProviderEventFinishesTheRow(bool paymentFailed)
    {
        await StartDeletionAsync();
        var (user, session, checkoutId, row) = await CustomerAsync();
        if (paymentFailed)
        {
            _ = Fake.Simulate(checkoutId, FakeCheckoutOutcome.PaymentFailed);
        }

        CancelAtPeriodEndFault.Arm(nameof(IBillingStore.RunExclusiveAsync), () => new BillingBusyException());

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        CancelAtPeriodEndFault.Fired.ShouldBeGreaterThan(0, "the lock was asked for");
        CancelAtPeriodEndFault.Disarm();
        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        var provider = await ProviderAsync(row);
        (provider.CancelAtPeriodEnd || provider.Status == ProviderSubscriptionStatus.Ended).ShouldBeTrue();
        (await RowAsync(row.Id)).Status.ShouldBe(SubscriptionStatus.Active, "not saved yet");

        var type = paymentFailed ? "customer.subscription.deleted" : "customer.subscription.updated";
        await ShouldSucceedAsync(Fake.CreateDelivery("evt_test_" + Guid.NewGuid().ToString("N"), type, row.ProviderSubscriptionId));

        (await RowAsync(row.Id)).Status.ShouldBe(paymentFailed ? SubscriptionStatus.Ended : SubscriptionStatus.CancelAtPeriodEnd);
    }

    [Fact]
    public async Task AScheduledMoveToPro_StillNamesPremiumInTheEmail()
    {
        await StartDeletionAsync();
        var (user, session, _, row) = await CustomerAsync("premiumMonthly");
        var bearer = await RefreshedTokenAsync(session);
        using (var move = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan", new { plan = "pro" }, bearer))
        {
            move.StatusCode.ShouldBe(HttpStatusCode.NoContent, await move.Content.ReadAsStringAsync(Token));
        }

        (await RowAsync(row.Id)).Tier.ShouldBe(BillingTier.Pro, "set-up");

        await ShouldBeNoContentAsync(await App.SendAsync(HttpMethod.Delete, Me, new { password = user.Password }, bearer));

        DeletionMails(user.Email).ShouldHaveSingleItem().ShouldContain("Premium");
    }

    [Fact]
    public async Task AnEmailThatCannotBeSent_DoesNotFailTheDeletion()
    {
        var sender = new SwitchableSender();
        await StartDeletionAsync(services =>
        {
            foreach (var registered in services.Where(d => d.ServiceType == typeof(IEmailSender)).ToList())
            {
                services.Remove(registered);
            }

            services.AddSingleton<IEmailSender>(sender);
        });
        var (user, session, _, row) = await CustomerAsync();
        sender.Broken = true;

        await ShouldBeNoContentAsync(await DeleteOwnAsync(user, session));

        sender.Refused.ShouldBeGreaterThan(0, "the e-mail was tried");
        (await StoredUserAsync(user.Id)).DeletedAt.ShouldNotBeNull();
        await ShouldBeStoppedAtPeriodEndAsync(row, user.Id);
    }

    private async Task StartAndPayPrepaidAsync(string bearer, bool trial)
    {
        var checkoutId = await StartCheckoutAsync(bearer, "proYearly", "prepaid", trial);
        if (!trial)
        {
            await CompleteAsync(checkoutId);
        }
    }

    private sealed class SwitchableSender : IEmailSender
    {
        public bool Broken { get; set; }

        public int Refused { get; private set; }

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            if (!Broken)
            {
                return Task.CompletedTask;
            }

            Refused++;
            throw new InvalidOperationException("The mail server is down (test).");
        }
    }
}
