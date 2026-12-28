using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// A paid prepaid year counts from its start by the clock (T1.3), although the billing job that records it runs only hourly.
/// The old year ended a minute ago and took <c>ProExpiresAt</c> with it.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class PrepaidRenewalAccessTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static readonly Dictionary<string, string?> JobsOn = new() { ["Billing:Jobs:Enabled"] = "true" };

    private DateTime Now => App.Clock.GetUtcNow().UtcDateTime;

    /// <summary>An account whose <paramref name="oldTier"/> year is just over (not yet swept) and lapsed.</summary>
    private async Task<(TestUser User, Guid OldYear)> LapsedAsync(BillingTier oldTier)
    {
        var level = oldTier == BillingTier.Pro ? RoleLevel.Pro : RoleLevel.Premium;
        var stored = Roles.StoredRolesFor(level);
        var user = await App.CreateUserAsync(stored[0], enrolled: false);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            foreach (var role in stored.Skip(1))
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }

                (await users.AddToRoleAsync(entity, role)).Succeeded.ShouldBeTrue();
            }
        }

        var end = Now.AddMinutes(-1);
        await DbAsync(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ProExpiresAt, end), Token));
        var old = await PrepaidSeed.AddYearAsync(Database, user.Id, oldTier, SubscriptionStatus.Active, end.AddYears(-1));
        return (user, old);
    }

    private async Task<JsonElement> MeAsync(string bearer)
    {
        using var response = await App.GetAsync("/api/v1/me", bearer);
        return await JsonOfAsync(response);
    }

    private async Task RunBillingJobAsync()
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/billing", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });
        await JsonOfAsync(response);
    }

    [Theory]
    [InlineData(BillingTier.Pro, BillingTier.Pro, "pro")]
    [InlineData(BillingTier.Pro, BillingTier.Premium, "premium")]
    [InlineData(BillingTier.Premium, BillingTier.Pro, "pro")]
    public async Task APaidRenewal_GivesItsPlanBeforeTheJob_AndTheJobRecordsTheSame(BillingTier oldTier, BillingTier newTier, string level)
    {
        await StartBillingAsync(JobsOn);
        var (user, oldYear) = await LapsedAsync(oldTier);
        var start = Now.AddMinutes(-1);
        var renewal = await PrepaidSeed.AddYearAsync(Database, user.Id, newTier, SubscriptionStatus.PendingStart, start);
        var session = await App.LoginAsync(user);

        var before = await MeAsync(session.AccessToken);
        var subscriptionBefore = (await SubscriptionOfAsync(session.AccessToken)).GetProperty("subscription");

        before.GetProperty("roleLevel").GetString().ShouldBe(level);
        before.GetProperty("proExpiresAt").GetDateTimeOffset().UtcDateTime.ShouldBe(start.AddYears(1), TimeSpan.FromSeconds(1));
        subscriptionBefore.GetProperty("status").GetString().ShouldBe("active");
        (await DbAsync(db => db.Subscriptions.Where(s => s.Id == renewal).Select(s => s.Status).SingleAsync(Token)))
            .ShouldBe(SubscriptionStatus.PendingStart, "nothing was recorded yet");

        await RunBillingJobAsync();

        var rows = await DbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.UserId == user.Id).ToDictionaryAsync(s => s.Id, Token));
        rows[renewal].Status.ShouldBe(SubscriptionStatus.Active);
        rows[oldYear].Status.ShouldBe(SubscriptionStatus.Ended);
        (await StoredUserAsync(user.Id)).ProExpiresAt!.Value.ShouldBe(start.AddYears(1), TimeSpan.FromSeconds(1));
        (await MeAsync(await RefreshedTokenAsync(session))).GetProperty("roleLevel").GetString().ShouldBe(level);
    }

    [Theory]
    [InlineData("unpaid")]
    [InlineData("refunded")]
    [InlineData("withdrawn")]
    [InlineData("cancelled")]
    [InlineData("organization")]
    public async Task AContractThatMustNotStart_GivesNothing(string kind)
    {
        await StartBillingAsync(JobsOn);
        var (user, _) = await LapsedAsync(BillingTier.Pro);
        var status = kind switch
        {
            "withdrawn" => SubscriptionStatus.Withdrawn,
            "cancelled" => SubscriptionStatus.Ended,
            _ => SubscriptionStatus.PendingStart,
        };
        await PrepaidSeed.AddYearAsync(
            Database, user.Id, BillingTier.Premium, status, Now.AddMinutes(-1),
            paid: kind != "unpaid",
            refunded: kind == "refunded" ? 100m : 0m,
            organizationId: kind == "organization" ? Guid.NewGuid() : null);
        var session = await App.LoginAsync(user);

        (await MeAsync(session.AccessToken)).GetProperty("roleLevel").GetString().ShouldBe("user");
    }

    [Fact]
    public async Task AfterARefundedRenewal_TheAccountCanBuyAgain()
    {
        await StartBillingAsync();
        var (user, _) = await LapsedAsync(BillingTier.Pro);
        var renewal = await PrepaidSeed.AddYearAsync(
            Database, user.Id, BillingTier.Pro, SubscriptionStatus.PendingStart, Now.AddMinutes(-1), refunded: 100m);
        var session = await App.LoginAsync(user);

        var checkout = await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid");

        checkout.ShouldNotBeNullOrWhiteSpace();
        (await DbAsync(db => db.Subscriptions.Where(s => s.UserId == user.Id && s.Id != renewal).AllAsync(s => s.Status == SubscriptionStatus.Ended, Token)))
            .ShouldBeTrue();
        (await DbAsync(db => db.Subscriptions.Where(s => s.Id == renewal).Select(s => s.Status).SingleAsync(Token)))
            .ShouldBe(SubscriptionStatus.Ended);
    }
}
