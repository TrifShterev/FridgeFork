using Microsoft.EntityFrameworkCore;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The error answers of SnapMyFridge (plan sections 9 and 12, criteria 11–12): another user's scan is 404, unsupported,
/// oversized and corrupt uploads answer before the AI and never use quota, and the confirm conflicts are 409 with localised
/// titles.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanErrorsApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    [Fact]
    public async Task AnotherUsersScan_IsA404_ForGetConfirmAndDelete()
    {
        await StartScansAsync();
        var owner = await SignInAtAsync(RoleLevel.Pro);
        var intruder = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(owner.Token, Photo(3000));
        var id = ScanId(scan);

        using (var get = await GetAsync($"{ScansUrl}/{id}", intruder.Token))
        {
            get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using (var confirm = await ConfirmAsync(intruder.Token, id, new { items = Array.Empty<object>() }))
        {
            confirm.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var delete = await App.SendAsync(HttpMethod.Delete, $"{ScansUrl}/{id}", bearer: intruder.Token);
        delete.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The owner's scan is still there, untouched.
        (await StatusOfAsync(id)).ShouldBe(FridgeScanStatus.Completed);
    }

    [Fact]
    public async Task AnUnsupportedType_Is415_AndNeverReachesTheAi_OrUsesQuota()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var calls = AiCalls;

        using var response = await ScanAsync(pro.Token, "just some text, not a photo"u8.ToArray(), contentType: "text/plain", fileName: "notes.txt");

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        body.GetProperty("code").GetString().ShouldBe("unsupported-image");
        AiCalls.ShouldBe(calls);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(0);
    }

    [Fact]
    public async Task AnOversizePhoto_Is413_AndNeverReachesTheAi_OrUsesQuota()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var calls = AiCalls;

        // A JPEG signature followed by more than the 5 MB file limit (the request itself stays under the 6 MB form limit).
        var huge = new byte[5 * 1024 * 1024 + 1];
        huge[0] = 0xFF;
        huge[1] = 0xD8;
        huge[2] = 0xFF;

        using var response = await ScanAsync(pro.Token, huge);

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.RequestEntityTooLarge, "payload-too-large");
        body.GetProperty("code").GetString().ShouldBe("image-too-large");
        AiCalls.ShouldBe(calls);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(0);
    }

    [Fact]
    public async Task ACorruptImage_Is400InvalidImage_AndNeverReachesTheAi_OrUsesQuota()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var calls = AiCalls;

        // The JPEG signature, then bytes that are no JPEG at all.
        var corrupt = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }.Concat(Enumerable.Repeat((byte)0x5A, 300)).ToArray();

        using var response = await ScanAsync(pro.Token, corrupt);

        var body = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-image");
        body.GetProperty("code").GetString().ShouldBe("invalid-image");
        AiCalls.ShouldBe(calls);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(0);
    }

    [Fact]
    public async Task ASecondConfirm_Is409ScanAlreadyConfirmed()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(3001));
        var body = new { items = new[] { new { detectionId = DetectionId(scan, "milk"), productId = ShoppingSeed.Milk } } };
        await ConfirmOkAsync(pro.Token, ScanId(scan), body);

        using var again = await ConfirmAsync(pro.Token, ScanId(scan), body);

        var problem = await again.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("scan-already-confirmed");
        (await FridgeRowsAsync(pro.UserId)).ShouldBe(1);
    }

    [Fact]
    public async Task ConfirmingAProcessingScan_Is409ScanNotConfirmable()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var processing = await InsertProcessingScanAsync(pro.UserId, Enumerable.Repeat((byte)7, 32).ToArray());

        using var response = await ConfirmAsync(pro.Token, processing, new { items = Array.Empty<object>() });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("scan-not-confirmable");
    }

    [Fact]
    public async Task ConfirmingAFailedScan_Is409ScanNotConfirmable()
    {
        await StartScansAsync(Settings(("Ai:Fake:VisionFailure", "Both")));
        var pro = await SignInAtAsync(RoleLevel.Pro);
        using (var failing = await ScanAsync(pro.Token, Photo(3002)))
        {
            failing.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        var failed = await WithDbAsync(db => db.FridgeScans.AsNoTracking().SingleAsync(Token));

        using var response = await ConfirmAsync(pro.Token, failed.Id, new { items = Array.Empty<object>() });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("scan-not-confirmable");
    }

    [Fact]
    public async Task AFullFridge_Is409FridgeFull_AndWritesNothing()
    {
        await StartScansAsync(Settings(("Fridge:MaxItems", "1")));
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Salt });
        var scan = await ScanOkAsync(pro.Token, Photo(3003));

        using var response = await ConfirmAsync(pro.Token, ScanId(scan), new { items = new[] { new { detectionId = DetectionId(scan, "milk"), productId = ShoppingSeed.Milk } } });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("fridge-full");
        (await FridgeRowsAsync(pro.UserId)).ShouldBe(1);
        (await StatusOfAsync(ScanId(scan))).ShouldBe(FridgeScanStatus.Completed);
    }

    [Fact]
    public async Task TheConflictTitles_AreLocalisedInBgEnAndFi()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(3004));
        var body = new { items = Array.Empty<object>() };
        await ConfirmOkAsync(pro.Token, ScanId(scan), body);

        var titles = new Dictionary<string, string>();
        foreach (var lang in new[] { "bg", "en", "fi" })
        {
            using var response = await ConfirmAsync(pro.Token, ScanId(scan), body, lang);
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            titles[lang] = problem.GetProperty("title").GetString()!;
        }

        titles.Values.ShouldAllBe(t => t.Length > 0);
        titles.Values.Distinct().Count().ShouldBe(3, string.Join(" | ", titles.Select(t => $"{t.Key}: {t.Value}")));
    }

    [Fact]
    public async Task AnUnknownScan_Is404_ForEveryRoute()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var missing = Guid.NewGuid();

        using (var get = await GetAsync($"{ScansUrl}/{missing}", pro.Token))
        {
            get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var confirm = await ConfirmAsync(pro.Token, missing, new { items = Array.Empty<object>() });
        confirm.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
