using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>The billing store members of the fixes, against SQL Server: claims, the application lock and the holder of a row.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BillingStoreRoundTests(SqlServerFixture database) : BillingTestBase(database)
{
    private async Task<T> InStoreAsync<T>(Func<IBillingStore, Task<T>> work)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IBillingStore>());
    }

    [Fact]
    public async Task AConfirmationClaim_IsExclusive_UntilReleasedOrAbandoned()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        App.Emails.Fail = true;
        await BuyAsync(session.AccessToken);
        App.Emails.Fail = false;
        var id = await DbAsync(db => db.ImmediateStartConsents.Where(c => c.UserId == user.Id).Select(c => c.Id).SingleAsync(Token));
        var at = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        Task<bool> ClaimAsync(DateTime claimedAt) => InStoreAsync(s => s.TryClaimConfirmationAsync(id, claimedAt, claimedAt.AddMinutes(-10), Token));

        (await ClaimAsync(at)).ShouldBeTrue();
        (await ClaimAsync(at.AddMinutes(1))).ShouldBeFalse("claimed");
        await InStoreAsync(async s => { await s.ReleaseConfirmationClaimAsync(id, at.AddMinutes(3), Token); return 0; });
        (await ClaimAsync(at.AddMinutes(1))).ShouldBeFalse("only the claim's own time releases it");
        (await ClaimAsync(at.AddMinutes(11))).ShouldBeTrue("abandoned");
        await InStoreAsync(async s => { await s.ReleaseConfirmationClaimAsync(id, at.AddMinutes(11), Token); return 0; });
        (await ClaimAsync(at.AddMinutes(12))).ShouldBeTrue("released");
        await InStoreAsync(async s => { await s.MarkConfirmationSentAsync(id, at.AddMinutes(12), Token); return 0; });
        (await ClaimAsync(at.AddHours(2))).ShouldBeFalse("sent");
    }

    [Fact]
    public async Task RunExclusive_RunsTwoCallersOfOneKey_OneAfterTheOther_AndOtherKeysTogether()
    {
        await StartBillingAsync();
        var running = 0;
        var most = 0;
        Task<int> Run(string key) => InStoreAsync(s => s.RunExclusiveAsync(
            key,
            TimeSpan.FromSeconds(20),
            async ct =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                await Task.Delay(500, ct);
                Interlocked.Decrement(ref running);
                return 0;
            },
            Token));

        await Task.WhenAll(Run("same"), Run("same"), Run("same"));
        most.ShouldBe(1);

        await Task.WhenAll(Run("one"), Run("two"));
        most.ShouldBe(2);

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    [Fact]
    public async Task TheHolderOfARow_ChangesOnlyThroughTheMove()
    {
        await StartBillingAsync();
        var (first, _) = await ConsumerAsync();
        var (second, _) = await ConsumerAsync();
        var organizationId = await App.CreateOrganizationAsync();
        var row = new Subscription
        {
            UserId = first.Id,
            OrganizationId = organizationId,
            Provider = PaymentProvider.Fake,
            ProviderSubscriptionId = "sub_store_1",
            Tier = BillingTier.Business,
            Status = SubscriptionStatus.Active,
            ContractConcludedAt = App.Clock.GetUtcNow().UtcDateTime,
            Quantity = 2,
        };
        var stored = (await InStoreAsync(s => s.AddSubscriptionIfNewAsync(row, Token))).Row;
        Task<Subscription> ReadAsync() => DbAsync(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.Id == stored.Id, Token));

        var stale = await ReadAsync();
        stale.UserId = second.Id;
        stale.OrganizationId = null;
        stale.Quantity = 5;
        await InStoreAsync(async s => { await s.UpdateSubscriptionAsync(stale, Token); return 0; });

        var updated = await ReadAsync();
        updated.Quantity.ShouldBe(5);
        updated.UserId.ShouldBe(first.Id);
        updated.OrganizationId.ShouldBe(organizationId);

        (await InStoreAsync(s => s.MoveOrganizationSubscriptionsAsync(organizationId, second.Id, App.Clock.GetUtcNow().UtcDateTime, Token))).ShouldBe(1);
        (await ReadAsync()).UserId.ShouldBe(second.Id);
    }
}
