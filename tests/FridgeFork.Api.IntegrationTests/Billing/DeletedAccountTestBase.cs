using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Shared set-up of the tests about the plan of a deleted account.</summary>
public abstract class DeletedAccountTestBase(SqlServerFixture database) : WebhookTestBase(database)
{
    protected const string Me = "/api/v1/me";

    private static readonly string[] DeletionSubjects =
    [
        "Абонаментът Ви за FridgeFork няма да се поднови",
        "Your FridgeFork subscription will not renew",
        "FridgeFork-tilauksesi ei uusiudu",
    ];

    /// <summary>Wraps the billing store and the gateway.</summary>
    protected Fault CancelAtPeriodEndFault { get; } = new();

    /// <summary>Wraps the gateway only.</summary>
    protected Fault CancelNowFault { get; } = new();

    protected static string AdminUser(Guid id) => $"/api/v1/admin/users/{id}";

    /// <summary>Billing with a late-payment grace (so "without grace" shows) and both ways to cancel behind a fault.</summary>
    protected Task StartDeletionAsync(Action<IServiceCollection>? more = null, Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(extra ?? []) { ["Billing:AccessGraceDays"] = "3" };
        return StartBillingAsync(settings, configureServices: services =>
        {
            BillingFaults.Wire(CancelAtPeriodEndFault, new Interleave())(services);
            var wired = services.Last(d => d.ServiceType == typeof(IPaymentGateway));
            services.Remove(wired);
            services.AddSingleton(provider => ArmedProxy.Wrap((IPaymentGateway)wired.ImplementationFactory!(provider), CancelNowFault));
            more?.Invoke(services);
        });
    }

    /// <summary>Any cancel call at the provider now fails the request, so a test shows that none is made.</summary>
    protected void ForbidCancelCalls()
    {
        CancelAtPeriodEndFault.Arm(nameof(IPaymentGateway.CancelAtPeriodEndAsync), () => new PaymentProviderUnreachableException());
        CancelNowFault.Arm(nameof(IPaymentGateway.CancelNowAsync), () => new PaymentProviderUnreachableException());
    }

    protected async Task<(TestUser User, ApiSession Session, string CheckoutId, Subscription Row)> CustomerAsync(
        string plan = "proMonthly", bool trial = false)
    {
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, plan, "autoRenew", trial);
        return (user, session, checkoutId, await StoredSubscriptionAsync(user.Id));
    }

    protected async Task<SubscriptionSnapshot> ProviderAsync(Subscription row) =>
        (await Fake.GetSubscriptionAsync(row.ProviderSubscriptionId!, Token)).ShouldNotBeNull();

    protected Task<Subscription> RowAsync(Guid subscriptionId) =>
        DbAsync(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.Id == subscriptionId, Token));

    protected Task<HttpResponseMessage> DeleteOwnAsync(TestUser user, ApiSession session) =>
        App.SendAsync(HttpMethod.Delete, Me, new { password = user.Password }, session.AccessToken);

    protected Task<HttpResponseMessage> AdminDeleteAsync(Guid userId, ApiSession admin) =>
        App.SendAsync(HttpMethod.Delete, AdminUser(userId), bearer: admin.AccessToken);

    protected Task<HttpResponseMessage> EraseAsync(Guid userId, ApiSession superAdmin) =>
        App.SendAsync(HttpMethod.Delete, AdminUser(userId) + "/permanent", bearer: superAdmin.AccessToken);

    protected async Task ShouldBeNoContentAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        }
    }

    /// <summary>Marks the account deleted in the database only, so nothing stops the plan.</summary>
    protected Task SoftDeleteInDbAsync(Guid userId, Guid? deletedBy = null)
    {
        var now = App.Clock.GetUtcNow();
        return DbAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.DeletedAt, now.UtcDateTime)
                .SetProperty(u => u.DeletedBy, deletedBy)
                .SetProperty(u => u.LockoutEnd, DateTimeOffset.MaxValue),
            Token));
    }

    protected async Task<ApiSession> SuperAdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync((await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return await App.LoginAdminAsync(admin);
    }

    /// <summary>The e-mails about a plan stopped by a deletion.</summary>
    protected List<string> DeletionMails(string email) =>
        [.. App.Emails.Sent
            .Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && DeletionSubjects.Contains(m.Subject))
            .Select(m => m.TextBody)];

    protected static bool OffersWithdrawal(string mail) => mail.Contains("/withdraw", StringComparison.Ordinal);

    /// <summary>The cancellation audit rows written because the account is deleted.</summary>
    protected async Task<List<AuditLog>> StopAuditsAsync() =>
        [.. (await App.AuditAsync("billing.subscription-canceled"))
            .Where(a => a.DetailsJson?.Contains("account-deleted", StringComparison.Ordinal) == true)];

    protected static DateTime AccessUntilOf(AuditLog audit) =>
        JsonDocument.Parse(audit.DetailsJson!).RootElement.GetProperty("accessUntil").GetDateTimeOffset().UtcDateTime;

    protected Task<List<(Guid Id, decimal Gross, decimal Refunded)>> MoneyAsync(Guid subscriptionId) =>
        DbAsync(async db => (await db.SubscriptionPayments.AsNoTracking()
                .Where(p => p.SubscriptionId == subscriptionId).OrderBy(p => p.Id).ToListAsync(Token))
            .Select(p => (p.Id, p.AmountGross, p.RefundedAmount)).ToList());

    /// <summary>Stopped at the period end: at the provider, on the row and on the audit trail.</summary>
    protected async Task ShouldBeStoppedAtPeriodEndAsync(Subscription before, Guid? actorId)
    {
        var provider = await ProviderAsync(before);
        provider.CancelAtPeriodEnd.ShouldBeTrue("the account is deleted, so the plan must not renew");
        provider.Status.ShouldNotBe(ProviderSubscriptionStatus.Ended, "the paid period runs on");
        var row = await RowAsync(before.Id);
        row.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        row.CurrentPeriodEnd.ShouldBe(before.CurrentPeriodEnd);
        var audit = (await StopAuditsAsync()).Where(a => a.TargetId == before.Id.ToString()).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(actorId);
        AccessUntilOf(audit).ShouldBe(before.CurrentPeriodEnd!.Value, TimeSpan.FromSeconds(1));
    }

    /// <summary>Ended at once: at the provider, on the row, the plan and the audit trail.</summary>
    protected async Task ShouldBeEndedAtOnceAsync(Subscription before)
    {
        (await ProviderAsync(before)).Status.ShouldBe(ProviderSubscriptionStatus.Ended);
        var row = await RowAsync(before.Id);
        row.Status.ShouldBe(SubscriptionStatus.Ended);
        row.PaymentFailedAt.ShouldBeNull();
        row.PaymentFailedInvoiceId.ShouldBeNull();
        (await HasPaidRoleAsync(before.UserId)).ShouldBeFalse();
        var audit = (await StopAuditsAsync()).Where(a => a.TargetId == before.Id.ToString()).ShouldHaveSingleItem();
        AccessUntilOf(audit).ShouldBe(App.Clock.GetUtcNow().UtcDateTime, TimeSpan.FromMinutes(1));
    }
}
