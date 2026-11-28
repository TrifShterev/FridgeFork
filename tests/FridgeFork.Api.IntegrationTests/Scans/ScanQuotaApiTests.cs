using Microsoft.EntityFrameworkCore;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// What uses quota and what does not (plan sections 9, 12, 18 criteria 4 and 14): a failed scan, a repeated photo, a reused
/// Idempotency-Key and the poor-photo allowance; and the fallback model answering once.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanQuotaApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    [Fact]
    public async Task AFailedScan_Is503ScanUnavailable_WithRetryAfter_AndUsesNoQuota()
    {
        await StartScansAsync(Settings(("Ai:Fake:VisionFailure", "Both")));
        var pro = await SignInAtAsync(RoleLevel.Pro);

        using var response = await ScanAsync(pro.Token, Photo(1000));

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "scan-unavailable");
        body.GetProperty("code").GetString().ShouldBe("scan-unavailable");
        response.Headers.RetryAfter.ShouldNotBeNull();
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(0);

        var failed = await WithDbAsync(db => db.FridgeScans.AsNoTracking().SingleAsync(Token));
        failed.Status.ShouldBe(FridgeScanStatus.Failed);
        failed.CountsTowardQuota.ShouldBeFalse();
        failed.FailureCode.ShouldBe("vision-unavailable");
    }

    [Fact]
    public async Task AFailedScan_IsNotInTheHistory()
    {
        await StartScansAsync(Settings(("Ai:Fake:VisionFailure", "Both")));
        var pro = await SignInAtAsync(RoleLevel.Pro);
        using (var failing = await ScanAsync(pro.Token, Photo(1001)))
        {
            failing.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        using var history = await GetAsync(ScansUrl, pro.Token);
        var page = await TestApp.JsonAsync(history);
        page.GetProperty("total").GetInt32().ShouldBe(0, "a failed scan is not in the history");
    }

    [Fact]
    public async Task ARepeatedPhoto_IsReturnedWithoutAnAiCall_AndUsesNoQuota()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var first = await ScanOkAsync(pro.Token, Photo(1100));
        var calls = AiCalls;

        var again = await ScanOkAsync(pro.Token, Photo(1100));

        again.GetProperty("repeated").GetBoolean().ShouldBeTrue();
        ScanId(again).ShouldBe(ScanId(first));
        AiCalls.ShouldBe(calls, "a repeat makes no AI call");
        Used(again.GetProperty("quota")).ShouldBe(1);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AReusedIdempotencyKey_IsReturnedWithoutAnAiCall_EvenForADifferentPhoto()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var first = await ScanOkAsync(pro.Token, Photo(1200), key: "retry-me-1");
        var calls = AiCalls;

        var retried = await ScanOkAsync(pro.Token, Photo(1201), key: "retry-me-1");

        retried.GetProperty("repeated").GetBoolean().ShouldBeTrue();
        ScanId(retried).ShouldBe(ScanId(first));
        AiCalls.ShouldBe(calls);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(1);
    }

    [Fact]
    public async Task APoorPhoto_IsEmpty_WithNoFoodVisible_AndDoesNotCount_UpToTheAllowance()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);

        for (var i = 0; i < 3; i++)
        {
            var poor = await ScanOkAsync(pro.Token, PoorPhoto(1300 + i));
            poor.GetProperty("detections").GetArrayLength().ShouldBe(0);
            poor.GetProperty("imageQuality").GetString().ShouldBe("noFoodVisible");
            Used(poor.GetProperty("quota")).ShouldBe(0, $"poor photo {i + 1} of the allowance is let off");
        }

        var fourth = await ScanOkAsync(pro.Token, PoorPhoto(1399));

        Used(fourth.GetProperty("quota")).ShouldBe(1, "the fourth poor photo of the day counts");
        (await ScanRowAsync(ScanId(fourth))).CountsTowardQuota.ShouldBeTrue();
    }

    [Fact]
    public async Task ThePrimaryModelFailing_IsAnsweredOnceByTheFallback_AndTheScanIsFlagged()
    {
        await StartScansAsync(Settings(("Ai:Fake:PrimaryFailure", "ProviderError")));
        var pro = await SignInAtAsync(RoleLevel.Pro);

        var scan = await ScanOkAsync(pro.Token, Photo(1400));

        scan.GetProperty("detections").GetArrayLength().ShouldBe(5);
        FallbackCalls.ShouldBe(1);
        var row = await ScanRowAsync(ScanId(scan));
        row.FromFallback.ShouldBeTrue();
        row.Model.ShouldBe("google/gemma-4-31b-it");
        row.Status.ShouldBe(FridgeScanStatus.Completed);
    }

    [Fact]
    public async Task AnAnswerFromThePrimaryModel_IsNotFlaggedAsFallback()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);

        var scan = await ScanOkAsync(pro.Token, Photo(1401));

        (await ScanRowAsync(ScanId(scan))).FromFallback.ShouldBeFalse();
        FallbackCalls.ShouldBe(0);
    }
}
