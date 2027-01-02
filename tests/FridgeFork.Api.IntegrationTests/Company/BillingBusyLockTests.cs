using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// A billing lock that stays taken for longer than the API waits for it (20 s): the caller gets 503 <c>billing-busy</c> with
/// <c>Retry-After</c>, nothing has changed, and the same request works once the lock is free. One test holds both locks at
/// once, so the suite waits only once.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class BillingBusyLockTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private const string Quote = "/api/v1/me/billing/checkout-quote";
    private const string Checkout = "/api/v1/me/billing/checkout";

    /// <summary>Takes the application lock and keeps it until the returned action is awaited.</summary>
    private async Task<Func<Task>> HoldAsync(string key)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = App.Factory.Services.CreateAsyncScope();
        var holding = scope.ServiceProvider.GetRequiredService<IBillingStore>().RunExclusiveAsync(
            key,
            TimeSpan.FromSeconds(5),
            async _ =>
            {
                entered.SetResult();
                await release.Task;
                return 0;
            },
            Token);
        await await Task.WhenAny(entered.Task, holding);
        return async () =>
        {
            release.SetResult();
            await holding;
            await scope.DisposeAsync();
        };
    }

    private static async Task ShouldBeBusyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
        JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().ShouldBe("billing-busy", text);
        response.Headers.RetryAfter.ShouldNotBeNull("Retry-After").Delta.ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AnOwnerChangeAndAPrepaidCheckout_WhileTheirLocksStayTaken_Answer503_AndWorkAfterwards()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        var buyer = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(buyer);
        using var quoted = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "prepaid", country = "FI" }, session.AccessToken);
        var wording = (await JsonOkAsync(quoted)).GetProperty("wordingVersion").GetString();
        var checkout = new { plan = "proYearly", methodGroup = "prepaid", country = "FI", wordingVersion = wording };
        var row = await RowAsync(tenant.OrganizationId);
        var releaseCustomer = await HoldAsync($"customer:{PaymentProvider.Fake}:{row.ProviderCustomerId}");
        var releaseCheckout = await HoldAsync($"checkout-prepaid:{buyer.Id:N}");

        try
        {
            var change = AssignAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);
            var purchase = App.PostAsync(Checkout, checkout, session.AccessToken);
            using var changed = await change;
            using var bought = await purchase;

            await ShouldBeBusyAsync(changed);
            await ShouldBeBusyAsync(bought);
            (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(tenant.Admin.Id, "the holder is unchanged");
            (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeTrue();
            (await IsOwnerAsync(successor.User.Id)).ShouldBeFalse();
            (await DbAsync(db => db.Subscriptions.CountAsync(s => s.UserId == buyer.Id, Token))).ShouldBe(0, "no contract was made");
        }
        finally
        {
            await releaseCustomer();
            await releaseCheckout();
        }

        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);
        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
        using var again = await App.PostAsync(Checkout, checkout, session.AccessToken);
        await JsonOkAsync(again);
    }

    /// <summary>
    /// Test 8 of the small gaps of the billing-row-races round: a soft-delete, a restore and an erase of an Owner take the
    /// customer lock too. Three companies, their locks held at once and the requests sent together, so the suite waits once.
    /// </summary>
    [Fact]
    public async Task T08_ADeletedRestoredOrErasedOwner_WhileTheLockStaysTaken_Is503_WithNothingChanged_AndWorksAfterwards()
    {
        var (first, superAdmin) = await StartAsync();
        Tenant[] tenants = [first, await NewTenantAsync("Second"), await NewTenantAsync("Third")];
        foreach (var tenant in tenants)
        {
            await SubscribeAsync(tenant.OrganizationId, superAdmin);
            await AssignOkAsync(superAdmin, tenant.OrganizationId, (await MemberAsync(tenant.OrganizationId)).User.Id);
        }

        var (deleted, restored, erased) = (tenants[0].Admin.Id, tenants[1].Admin.Id, tenants[2].Admin.Id);
        var deletedAt = DateTime.UtcNow;
        await DbAsync(db => db.Users.Where(u => u.Id == restored || u.Id == erased)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, deletedAt), Token));
        Task<HttpResponseMessage>[] Send() =>
        [
            SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{deleted}", superAdmin),
            SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{restored}/restore", superAdmin, new { }),
            SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{erased}/permanent", superAdmin),
        ];
        async Task<int> AuditsAsync() =>
            (await App.AuditAsync("users.soft-delete")).Count + (await App.AuditAsync("users.restore")).Count + (await App.AuditAsync("users.erase")).Count;
        var audits = await AuditsAsync();
        var holders = new List<Guid>();
        var releases = new List<Func<Task>>();
        foreach (var tenant in tenants)
        {
            var row = await RowAsync(tenant.OrganizationId);
            holders.Add(row.UserId);
            releases.Add(await HoldAsync($"customer:{PaymentProvider.Fake}:{row.ProviderCustomerId}"));
        }

        try
        {
            foreach (var response in await Task.WhenAll(Send()))
            {
                using (response)
                {
                    await ShouldBeBusyAsync(response);
                }
            }

            (await UserAsync(deleted)).DeletedAt.ShouldBeNull("not deleted");
            (await UserAsync(restored)).DeletedAt.ShouldNotBeNull("not restored");
            (await UserAsync(erased)).DeletedAt.ShouldNotBeNull("not erased");
            for (var i = 0; i < tenants.Length; i++)
            {
                (await RowAsync(tenants[i].OrganizationId)).UserId.ShouldBe(holders[i], "the holder is unchanged");
            }

            (await AuditsAsync()).ShouldBe(audits);
        }
        finally
        {
            foreach (var release in releases)
            {
                await release();
            }
        }

        foreach (var pending in Send())
        {
            using var response = await pending;
            response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(Token));
        }

        (await UserAsync(deleted)).DeletedAt.ShouldNotBeNull();
        (await UserAsync(restored)).DeletedAt.ShouldBeNull();
        (await DbAsync(db => db.Users.AnyAsync(u => u.Id == erased, Token))).ShouldBeFalse();
        (await RowAsync(tenants[0].OrganizationId)).UserId.ShouldNotBe(deleted, "a live Owner holds the subscription");
        (await RowAsync(tenants[2].OrganizationId)).UserId.ShouldNotBe(erased);
    }
}
