using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The billing store members behind the race fixes, against SQL Server.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BillingStoreRaceTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static readonly JsonSerializerOptions Columns = new() { ReferenceHandler = ReferenceHandler.IgnoreCycles };

    private async Task<T> InStoreAsync<T>(Func<IBillingStore, Task<T>> work)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IBillingStore>());
    }

    [Fact]
    public async Task ALockThatIsNotGrantedInTime_IsBillingBusy_AndTheWorkDoesNotRun()
    {
        await StartBillingAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = InStoreAsync(s => s.RunExclusiveAsync(
            "busy",
            TimeSpan.FromSeconds(5),
            async _ =>
            {
                entered.SetResult();
                await release.Task;
                return 0;
            },
            Token));
        await entered.Task;
        var ran = false;

        await Should.ThrowAsync<BillingBusyException>(() => InStoreAsync(s => s.RunExclusiveAsync(
            "busy",
            TimeSpan.FromMilliseconds(200),
            _ =>
            {
                ran = true;
                return Task.FromResult(0);
            },
            Token)));

        release.SetResult();
        await holding;
        ran.ShouldBeFalse();
    }

    private async Task<Subscription> BoughtAsync()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        var row = await StoredSubscriptionAsync(user.Id);
        row.ProviderCustomerId.ShouldNotBeNull();
        row.ProviderSubscriptionId.ShouldNotBeNull();
        row.ProviderCheckoutId.ShouldNotBeNull();
        return row;
    }

    [Fact]
    public async Task AnUpdateFromACopyWithoutProviderReferences_KeepsTheStoredOnes()
    {
        var row = await BoughtAsync();
        var copy = await StoredSubscriptionAsync(row.UserId);
        copy.ProviderCustomerId = null;
        copy.ProviderSubscriptionId = null;
        copy.ProviderCheckoutId = null;
        copy.Status = SubscriptionStatus.CancelAtPeriodEnd;

        await InStoreAsync(async s => { await s.UpdateSubscriptionAsync(copy, Token); return 0; });

        var stored = await StoredSubscriptionAsync(row.UserId);
        stored.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd, "the rest is written");
        stored.ProviderCustomerId.ShouldBe(row.ProviderCustomerId);
        stored.ProviderSubscriptionId.ShouldBe(row.ProviderSubscriptionId);
        stored.ProviderCheckoutId.ShouldBe(row.ProviderCheckoutId);
    }

    [Fact]
    public async Task SettingTheProviderCustomer_WritesNoOtherColumn()
    {
        var row = await BoughtAsync();

        await InStoreAsync(async s => { await s.SetProviderCustomerAsync(row.Id, "cus_other", Token); return 0; });

        var stored = await StoredSubscriptionAsync(row.UserId);
        stored.ProviderCustomerId.ShouldBe("cus_other");
        stored.ProviderCustomerId = row.ProviderCustomerId;
        JsonSerializer.Serialize(stored, Columns).ShouldBe(JsonSerializer.Serialize(row, Columns));
        await InStoreAsync(async s => { await s.SetProviderCustomerAsync(Guid.NewGuid(), "cus_none", Token); return 0; });
    }
}
