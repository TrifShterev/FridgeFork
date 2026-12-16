using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// Who may scan and how often (plan section 18, criteria 1–3; section 12 limits): the guest and User refusals, the feature
/// switch, the Pro daily quota with its race, the levels with no daily limit, and the burst limit every tier shares.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanAccessApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    [Fact]
    public async Task AGuest_Gets401_OnEveryScanRoute()
    {
        await StartScansAsync();

        using (var post = await ScanAsync(bearer: null, Photo(1)))
        {
            post.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach (var path in new[] { QuotaUrl, ScansUrl, $"{ScansUrl}/{Guid.NewGuid()}" })
        {
            using var response = await GetAsync(path, bearer: null);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        using var delete = await App.SendAsync(HttpMethod.Delete, $"{ScansUrl}/{Guid.NewGuid()}", bearer: null);
        delete.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AUser_Gets403FeatureRequiresPro_OnTheScanAndTheQuota()
    {
        await StartScansAsync();
        var user = await SignInAtAsync(RoleLevel.User);

        using (var post = await ScanAsync(user.Token, Photo(1)))
        {
            var body = await post.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
            body.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
        }

        using var quota = await GetAsync(QuotaUrl, user.Token);
        quota.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TheFeatureSwitchedOff_Gives403FeatureDisabled_EvenForAPro()
    {
        await StartScansAsync(Settings(("SnapFridge:Enabled", "false")));
        var pro = await SignInAtAsync(RoleLevel.Pro);

        using var post = await ScanAsync(pro.Token, Photo(2));

        var body = await post.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        body.GetProperty("code").GetString().ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task AProUsersFourthScanInADay_Is429ScanQuotaExceeded_WithRetryAfter()
    {
        await StartScansAsync(SmallProCaps.Settings);
        var pro = await SignInAtAsync(RoleLevel.Pro);

        for (var i = 0; i < 3; i++)
        {
            (await ScanOkAsync(pro.Token, Photo(10 + i))).GetProperty("repeated").GetBoolean().ShouldBeFalse();
        }

        using var fourth = await ScanAsync(pro.Token, Photo(99));

        var body = await fourth.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "scan-quota-exceeded");
        body.GetProperty("code").GetString().ShouldBe("scan-quota-exceeded");
        body.GetProperty("limit").GetInt32().ShouldBe(3);
        body.GetProperty("used").GetInt32().ShouldBe(3);
        fourth.Headers.RetryAfter.ShouldNotBeNull();
        var seconds = fourth.Headers.RetryAfter!.Delta!.Value.TotalSeconds;
        seconds.ShouldBeGreaterThan(0);
        seconds.ShouldBeLessThanOrEqualTo(24 * 3600);
    }

    [Fact]
    public async Task TwoOrMoreParallelScans_CannotGoAboveThreeForAPro()
    {
        await StartScansAsync(SmallProCaps.Settings);
        var pro = await SignInAtAsync(RoleLevel.Pro);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => ScanAsync(pro.Token, Photo(200 + i))));
        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(3);
            responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests).ShouldBe(2);
            (await QuotaOkAsync(pro.Token)).GetProperty("usedToday").GetInt32().ShouldBe(3);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task PremiumAdminAndSuperAdmin_AreNotStoppedByTheDailyQuota_ButTheBurstLimitStillApplies(RoleLevel level)
    {
        // Six a minute for the test, so the burst limit can be reached in a few requests.
        await StartScansAsync(Settings(("RateLimits:FridgeScan:PermitLimit", "6")));
        var account = await SignInAtAsync(level);

        for (var i = 0; i < 6; i++)
        {
            (await ScanOkAsync(account.Token, Photo(300 + i))).GetProperty("quota").GetProperty("dailyLimit").ValueKind
                .ShouldBe(System.Text.Json.JsonValueKind.Null);
        }

        using var seventh = await ScanAsync(account.Token, Photo(399));

        var body = await seventh.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        body.GetProperty("status").GetInt32().ShouldBe(429);
        seventh.Headers.RetryAfter.ShouldNotBeNull();
        (await QuotaOkAsync(account.Token)).GetProperty("dailyLimit").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task TheBurstLimit_AppliesToAProToo_BeforeTheDailyLimitIsReached()
    {
        // Two a minute for the test, while a Pro may scan three a day: the burst policy stops the third request first.
        await StartScansAsync(Settings(("RateLimits:FridgeScan:PermitLimit", "2")));
        var pro = await SignInAtAsync(RoleLevel.Pro);

        (await ScanOkAsync(pro.Token, Photo(400))).GetProperty("id").GetGuid().ShouldNotBe(Guid.Empty);
        (await ScanOkAsync(pro.Token, Photo(401))).GetProperty("id").GetGuid().ShouldNotBe(Guid.Empty);

        using var third = await ScanAsync(pro.Token, Photo(402));
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
    }

    [Fact]
    public async Task TheMonthlyCap_AnswersScanUnavailable_WithRetryAfter_AndNoQuotaUsed()
    {
        await StartScansAsync(Settings(("SnapFridge:MonthlyCap", "1")));
        var pro = await SignInAtAsync(RoleLevel.Pro);
        (await ScanOkAsync(pro.Token, Photo(500))).GetProperty("id").GetGuid().ShouldNotBe(Guid.Empty);

        using var capped = await ScanAsync(pro.Token, Photo(501));

        var body = await capped.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "scan-unavailable");
        body.GetProperty("code").GetString().ShouldBe("scan-unavailable");
        capped.Headers.RetryAfter.ShouldNotBeNull();
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(1);
    }
}
