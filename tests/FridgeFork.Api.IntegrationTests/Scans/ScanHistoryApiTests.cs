using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// Scan history (list, get, delete), the capabilities on <c>/me</c>, the admin statistics, and what a scan leaves on disk
/// (plan sections 7, 13 and 18 criteria 12–13): nothing is kept, and deleting history never touches the fridge.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ScanHistoryApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    private const string StatsUrl = "/api/v1/admin/fridge-scans/stats";

    [Fact]
    public async Task TheHistory_ListsGetsAndDeletesTheOwnersScans()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(4000));

        var list = await TestApp.JsonAsync(await GetAsync(ScansUrl, pro.Token));
        list.GetProperty("total").GetInt32().ShouldBe(1);
        var item = list.GetProperty("items")[0];
        item.GetProperty("id").GetGuid().ShouldBe(ScanId(scan));
        item.GetProperty("status").GetString().ShouldBe("completed");
        item.GetProperty("detectionCount").GetInt32().ShouldBe(5);
        item.GetProperty("addedCount").GetInt32().ShouldBe(0);

        var one = await TestApp.JsonAsync(await GetAsync($"{ScansUrl}/{ScanId(scan)}", pro.Token));
        one.GetProperty("detections").GetArrayLength().ShouldBe(5);

        using var delete = await App.SendAsync(HttpMethod.Delete, $"{ScansUrl}/{ScanId(scan)}", bearer: pro.Token);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var gone = await GetAsync($"{ScansUrl}/{ScanId(scan)}", pro.Token);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestApp.JsonAsync(await GetAsync(ScansUrl, pro.Token))).GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task DeletingAConfirmedScan_LeavesTheFridgeAlone()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(4001));
        await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { new { detectionId = DetectionId(scan, "milk"), productId = ShoppingSeed.Milk } } });

        using var delete = await App.SendAsync(HttpMethod.Delete, $"{ScansUrl}/{ScanId(scan)}", bearer: pro.Token);

        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await FridgeRowsAsync(pro.UserId)).ShouldBe(1);
        (await ScanRowsAsync(pro.UserId)).ShouldBe(0);
    }

    [Theory]
    [InlineData(RoleLevel.User, false, 0)]
    [InlineData(RoleLevel.Pro, true, 3)]
    [InlineData(RoleLevel.Premium, true, null)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public async Task Me_ShowsTheScanCapabilityAndTheDailyLimit_AtEachLevel(RoleLevel level, bool canScan, int? limit)
    {
        await StartScansAsync();
        var account = await SignInAtAsync(level);

        using var response = await App.GetAsync("/api/v1/me", account.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var capabilities = (await TestApp.JsonAsync(response)).GetProperty("capabilities");
        capabilities.GetProperty("canSnapFridge").GetBoolean().ShouldBe(canScan);
        var daily = capabilities.GetProperty("snapFridgeDailyLimit");
        if (limit is null)
        {
            daily.ValueKind.ShouldBe(JsonValueKind.Null);
        }
        else
        {
            daily.GetInt32().ShouldBe(limit.Value);
        }
    }

    [Fact]
    public async Task TheAdminStatistics_AreAdminOnly()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await ScanOkAsync(pro.Token, Photo(4002));

        using (var asPro = await App.GetAsync(StatsUrl, pro.Token))
        {
            asPro.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var admin = await SignInAtAsync(RoleLevel.Admin);
        var stats = await TestApp.JsonAsync(await App.GetAsync($"{StatsUrl}?days=7", admin.Token));

        stats.GetProperty("monthToDate").GetInt32().ShouldBe(1);
        stats.GetProperty("monthlyCap").GetInt32().ShouldBe(20_000);
        stats.GetProperty("daily").GetArrayLength().ShouldBe(1);
        stats.GetProperty("daily")[0].GetProperty("scans").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AScan_LeavesNoImageOnDiskOrInTheTempFolder()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var before = ImageFilesOnDisk();

        await ScanOkAsync(pro.Token, Photo(4003));
        await ScanOkAsync(pro.Token, PoorPhoto(4004));

        var created = ImageFilesOnDisk().Except(before).ToList();
        created.ShouldBeEmpty("a scan keeps no image file: the photo lives only in the request's memory");
    }

    /// <summary>
    /// The image files (by their magic bytes) under the local storage folder and the user's temp folder, at the top level and
    /// one folder down. Other tests and the host write logs and data, so only image bytes are looked for.
    /// </summary>
    private static HashSet<string> ImageFilesOnDisk()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { LocalRoot(), Path.GetTempPath() })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true });
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (IsImage(file))
                {
                    found.Add(file);
                }
            }
        }

        return found;
    }

    private static string LocalRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
            {
                return Path.Combine(dir.FullName, ".local");
            }
        }

        return Path.Combine(AppContext.BaseDirectory, ".local");
    }

    private static bool IsImage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[8];
            var read = stream.Read(head, 0, head.Length);
            return read >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF
                || read >= 8 && head.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
