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
}
