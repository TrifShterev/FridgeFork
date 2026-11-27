using System.IO.Enumeration;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// Scan history (list, get, delete), the capabilities on <c>/me</c>, the admin statistics, and what a scan leaves on disk
/// (plan sections 7, 13 and 18 criteria 12–13): nothing is kept, and deleting history never touches the fridge.
/// </summary>
[Collection(DatabaseCollection.Serial)]
[Trait("DbGroup", "Serial")]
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
        var roots = ScanRoots();
        var before = Snapshot(roots);

        // The watched places must really report an image written there: the scope is narrower than all of .local and %TEMP%.
        AssertCanariesAreSeen(roots, before);

        await ScanOkAsync(pro.Token, Photo(4003));
        await ScanOkAsync(pro.Token, PoorPhoto(4004));

        var created = ImagesAddedOrChangedSince(before, roots);
        created.ShouldBeEmpty("a scan keeps no image file: the photo lives only in the request's memory");
    }

    // ---------------------------------------------------------------- what a scan could leave behind

    // Where the API under test can write an uploaded photo:
    //  - the image store's root (Storage:RootDirectory, default <repo>/.local/storage), the whole tree;
    //  - the temp folder's top level, where ASP.NET Core spills a large multipart body ("ASPNETCORE_<guid>.tmp") and
    //    where any Path.GetTempFileName() lands;
    //  - one level under a temp folder that is the app's or the test host's own (ff*, FridgeFork*, ASPNETCORE*).
    // The rest of .local (e2e logs, importer staging, ...) and of the temp folder is not a place the API writes to. Walking
    // all of it (about 22k + 14k files, each one opened) is what made this test hang.
    private sealed record WatchedRoot(string Path, bool Recursive);

    private readonly record struct FileStamp(long Length, long WriteTicksUtc);

    private List<WatchedRoot> ScanRoots()
    {
        var services = App.Factory.Services;
        var storage = services.GetRequiredService<IOptions<StorageOptions>>().Value;
        var environment = services.GetRequiredService<IHostEnvironment>();
        var storageRoot = StorageServiceCollectionExtensions.ResolveRoot(storage.RootDirectory, environment.ContentRootPath);
        Directory.CreateDirectory(storageRoot);

        var temp = Path.GetTempPath();
        var roots = new List<WatchedRoot> { new(storageRoot, true), new(temp, false) };
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(temp))
            {
                var name = Path.GetFileName(directory);
                if (name.StartsWith("ff", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("FridgeFork", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("ASPNETCORE", StringComparison.OrdinalIgnoreCase))
                {
                    roots.Add(new WatchedRoot(directory, true));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The top level of the temp folder is still watched.
        }

        return roots;
    }

    /// <summary>
    /// Path, length and write time of every regular file under the roots. Only metadata is read here: no file is opened, so a
    /// FIFO, socket or device in a temp folder (a Linux runner has <c>clr-debug-pipe-*</c>) cannot block the walk. Reparse
    /// points are skipped, and so is anything shorter than the 8 bytes a signature needs (a FIFO, socket or device reports 0).
    /// </summary>
    private static Dictionary<string, FileStamp> Snapshot(IEnumerable<WatchedRoot> roots)
    {
        var found = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(r => Directory.Exists(r.Path)))
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = root.Recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Device,
            };
            var entries = new FileSystemEnumerable<KeyValuePair<string, FileStamp>>(
                root.Path,
                (ref FileSystemEntry entry) => new KeyValuePair<string, FileStamp>(entry.ToFullPath(), new FileStamp(entry.Length, entry.LastWriteTimeUtc.UtcTicks)),
                options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && entry.Length >= 8,
            };

            foreach (var (path, stamp) in entries)
            {
                found[path] = stamp;
            }
        }

        return found;
    }

    /// <summary>The image files (by their magic bytes) that are new, or changed in length or write time, since <paramref name="before"/>.</summary>
    private static List<string> ImagesAddedOrChangedSince(Dictionary<string, FileStamp> before, IEnumerable<WatchedRoot> roots) =>
        [.. Snapshot(roots)
            .Where(file => !before.TryGetValue(file.Key, out var old) || old != file.Value)
            .Select(file => file.Key)
            .Where(IsImage)];

    private static void AssertCanariesAreSeen(List<WatchedRoot> roots, Dictionary<string, FileStamp> before)
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        var canaries = new[] { roots[0].Path, roots[1].Path }
            .Select(folder => Path.Combine(folder, "ff-scan-canary-" + Guid.NewGuid().ToString("N") + ".png"))
            .ToList();
        try
        {
            foreach (var canary in canaries)
            {
                File.WriteAllBytes(canary, png);
            }

            var seen = ImagesAddedOrChangedSince(before, roots);
            foreach (var canary in canaries)
            {
                seen.ShouldContain(canary, "the watched folders must report an image written to them");
            }
        }
        finally
        {
            foreach (var canary in canaries)
            {
                File.Delete(canary);
            }
        }
    }

    private static bool IsImage(string path)
    {
        try
        {
            // The first 8 bytes only, opened shared so a writer that still holds the file does not matter.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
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
