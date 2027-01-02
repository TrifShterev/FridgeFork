using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// A cancelled Business subscription that still runs (409 <c>business-subscription-ending</c> with the end date), and a trial
/// that is over by the clock before any webhook says so.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CancelledBusinessTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private async Task<JsonElement> BusinessAsync(Guid organizationId, string superAdmin)
    {
        using var response = await GetAsync(Business(organizationId), superAdmin);
        return await JsonOkAsync(response);
    }

    private async Task CancelAsync(Guid organizationId, string superAdmin)
    {
        using var cancel = await SendAsync(HttpMethod.Post, Business(organizationId, "-cancel"), superAdmin, new { });
        await JsonOkAsync(cancel);
    }

    [Theory]
    [InlineData("en", "cancelled but still runs", "You can send a new checkout link after that")]
    [InlineData("bg", "прекратен, но все още действа", "можете да изпратите нова връзка")]
    [InlineData("fi", "peruutettu, mutta se on vielä voimassa", "voit lähettää uuden maksulinkin")]
    public async Task ANewLink_WhileItStillRuns_Is409_WithTheEndDate(string language, string title, string detail)
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        await CancelAsync(tenant.OrganizationId, superAdmin);
        var endsAt = (await BusinessAsync(tenant.OrganizationId, superAdmin)).GetProperty("currentPeriodEnd").GetDateTimeOffset();

        using var response = await App.SendAsync(
            HttpMethod.Post,
            Business(tenant.OrganizationId, "-checkout"),
            new { kitchens = 2, period = "monthly" },
            superAdmin,
            headers: new Dictionary<string, string> { ["Accept-Language"] = language });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("business-subscription-ending");
        problem.GetProperty("endsAt").GetDateTimeOffset().ShouldBe(endsAt, TimeSpan.FromSeconds(1));
        problem.GetProperty("title").GetString()!.ShouldContain(title);
        problem.GetProperty("detail").GetString()!.ShouldContain(detail);
        problem.GetProperty("detail").GetString()!.ShouldContain(endsAt.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task AnOldLink_SaysTheSubscriptionIsEnding_AndANewOneWorksAfterTheEnd()
    {
        var (tenant, superAdmin) = await StartAsync();
        var link = await SendLinkAsync(tenant.OrganizationId, superAdmin);
        var sessionId = SessionIdOf(await FollowAsync(link));
        await CompleteAsync(sessionId);
        await CancelAsync(tenant.OrganizationId, superAdmin);

        (await FollowAsync(link)).ShouldContain("business=subscription-ending");

        await CompleteAsync(sessionId, "end");

        SessionIdOf(await FollowAsync(await SendLinkAsync(tenant.OrganizationId, superAdmin)));
    }

    [Fact]
    public async Task ATrialThatIsOverByTheClock_IsActive_WithoutATrialEnd()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var running = await BusinessAsync(tenant.OrganizationId, superAdmin);
        running.GetProperty("status").GetString().ShouldBe("trialing");
        running.GetProperty("trialEndsAt").ValueKind.ShouldBe(JsonValueKind.String);

        // The trial ends (moved into the past, so the sessions stay valid) and no webhook has said anything yet.
        var ended = App.Clock.GetUtcNow().UtcDateTime.AddHours(-1);
        await DbAsync(db => db.Subscriptions.Where(s => s.OrganizationId == tenant.OrganizationId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TrialEndsAt, ended).SetProperty(x => x.CurrentPeriodEnd, ended), Token));
        var over = await BusinessAsync(tenant.OrganizationId, superAdmin);

        over.GetProperty("status").GetString().ShouldBe("active");
        (over.TryGetProperty("trialEndsAt", out var trialEndsAt) && trialEndsAt.ValueKind != JsonValueKind.Null).ShouldBeFalse();
    }
}
