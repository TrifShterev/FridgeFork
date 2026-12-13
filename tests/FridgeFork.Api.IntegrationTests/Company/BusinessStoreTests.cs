using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>Store contracts of the plans round: the prepaid-trial window and the idempotent Business sync.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BusinessStoreTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    [Fact]
    public async Task SetBusinessPlan_WithNothingChanged_LeavesUpdatedAtAlone_AndWithAChange_MovesIt()
    {
        var tenant = await StartTenantAsync();
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        var expires = DateTime.UtcNow.AddDays(30);
        var first = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var later = new DateTime(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc);

        (await store.SetBusinessPlanAsync(new OrganizationBusinessUpdate(tenant.OrganizationId, OrganizationPlan.Business, 3, expires, first), Token)).ShouldBe(OrganizationWriteOutcome.Done);
        (await store.SetBusinessPlanAsync(new OrganizationBusinessUpdate(tenant.OrganizationId, OrganizationPlan.Business, 3, expires, later), Token)).ShouldBe(OrganizationWriteOutcome.Done);
        (await UpdatedAtAsync(tenant.OrganizationId)).ShouldBe(first, "nothing changed, so the second call did not touch the row");

        await store.SetBusinessPlanAsync(new OrganizationBusinessUpdate(tenant.OrganizationId, OrganizationPlan.Business, 4, expires, later), Token);
        (await UpdatedAtAsync(tenant.OrganizationId)).ShouldBe(later);
    }

    [Fact]
    public async Task SetBusinessPlan_ForAnUnknownOrganization_IsNotFound()
    {
        await StartSeededAsync();
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();

        (await store.SetBusinessPlanAsync(new OrganizationBusinessUpdate(Guid.NewGuid(), OrganizationPlan.Business, 1, null, DateTime.UtcNow), Token))
            .ShouldBe(OrganizationWriteOutcome.NotFound);
    }

    [Fact]
    public async Task ListPrepaidTrials_ReturnsOnlyRunningPrepaidTrials_InTheHalfOpenWindow_OldestFirst_UpToMax()
    {
        await StartSeededAsync();
        var from = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(3);
        var inside1 = await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.Prepaid, from.AddHours(1));
        var inside2 = await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.Prepaid, from.AddDays(2));
        await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.Prepaid, from);          // lower bound is inclusive
        await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.Prepaid, to);            // upper bound is exclusive
        await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.Prepaid, from.AddDays(-1));
        await AddSubscriptionAsync(SubscriptionStatus.Trialing, RenewalMode.AutoRenew, from.AddDays(1)); // not prepaid
        await AddSubscriptionAsync(SubscriptionStatus.Active, RenewalMode.Prepaid, from.AddDays(1));     // not trialing
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IBillingStore>();

        var all = await store.ListPrepaidTrialsAsync(from, to, 100, Token);
        var capped = await store.ListPrepaidTrialsAsync(from, to, 1, Token);

        all.Select(s => s.TrialEndsAt!.Value).ShouldBe([from, inside1.TrialEndsAt!.Value, inside2.TrialEndsAt!.Value]);
        capped.Count.ShouldBe(1);
        capped[0].TrialEndsAt.ShouldBe(from);
    }

    private async Task<DateTime> UpdatedAtAsync(Guid organizationId) =>
        await WithDbAsync(db => db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.UpdatedAt).SingleAsync(Token));

    private async Task<Subscription> AddSubscriptionAsync(SubscriptionStatus status, RenewalMode mode, DateTime trialEnd)
    {
        var user = await App.CreateUserAsync();
        var now = DateTime.UtcNow;
        var subscription = new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Tier = BillingTier.Pro,
            Period = BillingPeriod.Yearly,
            RenewalMode = mode,
            Status = status,
            TrialEndsAt = trialEnd,
            CurrentPeriodEnd = trialEnd,
            ContractConcludedAt = now,
        };
        await WithDbAsync(async db =>
        {
            db.Subscriptions.Add(subscription);
            await db.SaveChangesAsync(Token);
            return 0;
        });
        return subscription;
    }
}
