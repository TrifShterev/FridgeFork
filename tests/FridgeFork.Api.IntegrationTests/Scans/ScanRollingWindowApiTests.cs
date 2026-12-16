using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The SnapMyFridge quota is a rolling 24 hours, not the UTC day: <c>resetsAt</c> is the oldest counted scan + 24 h, a scan
/// frees up 24 h after it was made, and the daily purge removes the spin ledger rows of the old days with the old scans.
/// Moving the test clock ends the host's sessions, so an account that spans a clock jump signs in again.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanRollingWindowApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    /// <summary>A Pro account that keeps its credentials, so it can sign in again after a clock jump.</summary>
    private async Task<(TestUser User, ApiSession Session)> ProAsync()
    {
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            foreach (var role in new[] { Roles.Pro })
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }

                (await users.AddToRoleAsync(entity, role)).Succeeded.ShouldBeTrue();
            }
        }

        return (user, await App.LoginAsync(user));
    }

    private async Task<DateTime> CreatedAtAsync(Guid scanId) => (await ScanRowAsync(scanId)).CreatedAt;

    [Fact]
    public async Task TheQuota_ResetsAt_IsTheOldestCountedScanPlus24Hours_NotMidnight()
    {
        await StartScansAsync();
        var (_, session) = await ProAsync();
        var first = await ScanOkAsync(session.AccessToken, Photo(3000));
        var oldest = await CreatedAtAsync(ScanId(first));
        await ScanOkAsync(session.AccessToken, Photo(3001));

        var quota = await QuotaOkAsync(session.AccessToken);

        Used(quota).ShouldBe(2);
        quota.GetProperty("resetsAt").GetDateTimeOffset()
            .ShouldBe(new DateTimeOffset(oldest.AddHours(24), TimeSpan.Zero), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A429OfTheScanLimit_CarriesTheResetTimeOfTheOldestScan()
    {
        await StartScansAsync(SmallProCaps.Settings);
        var (_, session) = await ProAsync();
        var oldest = ScanId(await ScanOkAsync(session.AccessToken, Photo(3200)));
        for (var i = 1; i < 3; i++)
        {
            await ScanOkAsync(session.AccessToken, Photo(3200 + i));
        }

        using var refused = await ScanAsync(session.AccessToken, Photo(3299));

        var problem = await refused.ShouldBeProblemAsync((HttpStatusCode)429, "scan-quota-exceeded");
        problem.GetProperty("resetsAt").GetDateTimeOffset()
            .ShouldBe(new DateTimeOffset((await CreatedAtAsync(oldest)).AddHours(24), TimeSpan.Zero), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ThePurge_RemovesTheSpinRowsOfTheOldDays_AlongWithTheScans()
    {
        await StartScansAsync();
        var (user, session) = await ProAsync();
        var suggestions = await App.PostAsync("/api/v1/suggestions", new
        {
            items = new[] { new { productId = ShoppingSeed.Tomato } },
            recipeRound = 1,
        }, session.AccessToken);
        suggestions.StatusCode.ShouldBe(HttpStatusCode.OK, await suggestions.Content.ReadAsStringAsync(Token));
        (await WithDbAsync(db => db.SpinUses.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(1, "the spin is charged");

        App.Clock.Advance(TimeSpan.FromDays(4));
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var purge = scope.ServiceProvider.GetRequiredService<PurgeScanHistoryHandler>();
            await purge.HandleAsync(Token);
        }

        // The spin ledger keeps three days; the four-day-old charge is gone.
        (await WithDbAsync(db => db.SpinUses.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(0);
    }
}
