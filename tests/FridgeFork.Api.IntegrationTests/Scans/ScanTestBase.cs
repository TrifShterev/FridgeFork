using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The shared plumbing of the SnapMyFridge API tests: the API over the shopping catalogue with the fake AI, users at any level
/// of the ladder, multipart uploads, the scan routes and the database rows behind them. Each concrete class carries
/// a <c>[Collection(DatabaseCollection.X)]</c> + <c>[Trait("DbGroup", "X")]</c> pair (X = A, B, C, D or Serial) and <c>[Trait("Category", "Database")]</c> itself.
/// </summary>
/// <remarks>
/// With the shopping catalogue and the fake vision answer (milk, egg x6, cherry tomato, cheddar cheese, yoghurt), a 64 px
/// photo gives five proposals: milk Ready (Exact), egg Ready (Exact, one-tap count 6), cherry tomato NeedsReview (Generalised
/// to tomato), cheddar cheese and yoghurt Unmatched.
/// </remarks>
public abstract class ScanTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected const string ScansUrl = "/api/v1/me/fridge/scans";
    protected const string QuotaUrl = "/api/v1/me/fridge/scans/quota";
    protected const string FridgeItemsUrl = "/api/v1/me/fridge/items";
    protected const string FridgeUrl = "/api/v1/me/fridge";

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A signed-in account of one level: the access token and the user id.</summary>
    protected sealed record SignedIn(string Token, Guid UserId);

    protected Task StartScansAsync(IReadOnlyDictionary<string, string?>? settings = null) =>
        StartAsync(ShoppingSeed.SeedAsync, settings);

    /// <summary>The settings that switch the fake vision to a failing state.</summary>
    protected static IReadOnlyDictionary<string, string?> Settings(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => (string?)p.Value);

    // ---------------------------------------------------------------- accounts

    /// <summary>
    /// An account at <paramref name="level"/>: the stored roles of that level (plan: Premium is Premium + Pro + User), signed in.
    /// Admin and above sign in with the authenticator, like a real admin.
    /// </summary>
    protected async Task<SignedIn> SignInAtAsync(RoleLevel level)
    {
        if (level >= RoleLevel.Admin)
        {
            var admin = await App.CreateUserAsync(Roles.Admin);
            await AddStoredRolesAsync(admin.Id, level);
            var session = await App.LoginAdminAsync(admin);
            return new SignedIn(session.AccessToken, admin.Id);
        }

        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await AddStoredRolesAsync(user.Id, level);
        var signedIn = await App.LoginAsync(user);
        return new SignedIn(signedIn.AccessToken, user.Id);
    }

    private async Task AddStoredRolesAsync(Guid userId, RoleLevel level)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<FridgeFork.Infrastructure.Persistence.ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var entity = await users.FindByIdAsync(userId.ToString()) ?? throw new InvalidOperationException("The test user is missing.");
        var have = await users.GetRolesAsync(entity);

        foreach (var role in Roles.StoredRolesFor(level).Where(r => !have.Contains(r)))
        {
            if (!await roles.RoleExistsAsync(role))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync(entity, role)).Succeeded.ShouldBeTrue();
        }
    }

    // ---------------------------------------------------------------- requests

    /// <summary>POST one photo to <c>/me/fridge/scans</c> as multipart <c>file</c>, with an optional Idempotency-Key.</summary>
    protected async Task<HttpResponseMessage> ScanAsync(
        string? bearer,
        byte[] photo,
        string? key = null,
        string contentType = "image/jpeg",
        string fileName = "fridge.jpg",
        string lang = "en")
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ScansUrl}?lang={lang}") { Content = form };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        return await App.Client.SendAsync(request, Token);
    }

    /// <summary>A scan that must succeed: its JSON (asserts 200).</summary>
    protected async Task<JsonElement> ScanOkAsync(string? bearer, byte[] photo, string? key = null)
    {
        using var response = await ScanAsync(bearer, photo, key);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected Task<HttpResponseMessage> GetAsync(string path, string? bearer) => App.GetAsync(path, bearer);

    protected async Task<JsonElement> QuotaOkAsync(string? bearer)
    {
        using var response = await GetAsync(QuotaUrl, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected Task<HttpResponseMessage> ConfirmAsync(string? bearer, Guid scanId, object body, string lang = "en") =>
        App.PostAsync($"{ScansUrl}/{scanId}/confirm?lang={lang}", body, bearer);

    protected async Task<JsonElement> ConfirmOkAsync(string? bearer, Guid scanId, object body)
    {
        using var response = await ConfirmAsync(bearer, scanId, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected Task<HttpResponseMessage> AddToFridgeAsync(string? bearer, object body) =>
        App.PostAsync(FridgeItemsUrl, body, bearer);

    protected async Task AddFridgeItemsAsync(string bearer, params object[] items)
    {
        using var response = await AddToFridgeAsync(bearer, new { items });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    protected async Task<JsonElement> FridgeOkAsync(string bearer)
    {
        using var response = await App.GetAsync($"{FridgeUrl}?lang=en", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    // ---------------------------------------------------------------- reading answers

    protected static JsonElement Detection(JsonElement scan, string label) =>
        scan.GetProperty("detections").EnumerateArray().Single(d => d.GetProperty("label").GetString() == label);

    protected static Guid DetectionId(JsonElement scan, string label) => Detection(scan, label).GetProperty("id").GetGuid();

    protected static string[] Labels(JsonElement scan) =>
        [.. scan.GetProperty("detections").EnumerateArray().Select(d => d.GetProperty("label").GetString()!)];

    protected static int Used(JsonElement quota) => quota.GetProperty("usedToday").GetInt32();

    protected static Guid ScanId(JsonElement scan) => scan.GetProperty("id").GetGuid();

    /// <summary>Every property name in the document, at any depth.</summary>
    protected static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var nested in PropertyNames(property.Value))
                    {
                        yield return nested;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var nested in PropertyNames(item))
                    {
                        yield return nested;
                    }
                }

                break;
        }
    }

    // ---------------------------------------------------------------- the fake AI

    /// <summary>How many answers the fake AI has given (every vision call counts once).</summary>
    protected int AiCalls => App.Factory.Services.GetRequiredService<FakeGeminiClient>().CallCount;

    protected int FallbackCalls => App.Factory.Services.GetRequiredService<FakeGeminiClient>().FallbackCallCount;

    // ---------------------------------------------------------------- the database

    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    protected Task<FridgeScan> ScanRowAsync(Guid scanId) =>
        WithDbAsync(db => db.FridgeScans.AsNoTracking().SingleAsync(s => s.Id == scanId, Token));

    protected Task<int> FridgeRowsAsync(Guid userId) =>
        WithDbAsync(db => db.UserFridgeItems.CountAsync(i => db.Fridges.Any(f => f.Id == i.FridgeId && f.UserId == userId), Token));

    protected Task<int> ScanRowsAsync(Guid userId) =>
        WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == userId, Token));

    protected Task<FridgeScanStatus> StatusOfAsync(Guid scanId) =>
        WithDbAsync(db => db.FridgeScans.AsNoTracking().Where(s => s.Id == scanId).Select(s => s.Status).SingleAsync(Token));

    /// <summary>Inserts a scan row directly (a Processing scan cannot be made synchronously through the API).</summary>
    protected async Task<Guid> InsertProcessingScanAsync(Guid userId, byte[] sha)
    {
        var id = Guid.CreateVersion7();
        await WithDbAsync(async db =>
        {
            db.FridgeScans.Add(new FridgeScan
            {
                Id = id,
                UserId = userId,
                CreatedAt = DateTime.UtcNow,
                Status = FridgeScanStatus.Processing,
                ImageSha256 = sha,
                ImageWidth = 64,
                ImageHeight = 64,
                ImageQuality = ScanImageQuality.None,
                CountsTowardQuota = true,
            });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        return id;
    }

    // ---------------------------------------------------------------- photos

    protected static byte[] Jpeg(int width, int height, SKColor? colour = null) => Encode(width, height, colour ?? SKColors.SteelBlue, SKEncodedImageFormat.Jpeg, 90);

    protected static byte[] Png(int width, int height) => Encode(width, height, SKColors.SteelBlue, SKEncodedImageFormat.Png, 100);

    /// <summary>A 64 px JPEG of a colour that depends on <paramref name="n"/>: a different fingerprint for each n.</summary>
    protected static byte[] Photo(int n) =>
        Jpeg(64, 64, new SKColor((byte)(n & 0xFF), (byte)((n >> 8) & 0xFF), (byte)((n * 37 + 11) & 0xFF)));

    /// <summary>A 1 px JPEG: the fake answers "no food" (a poor photo), and each n is a different file.</summary>
    protected static byte[] PoorPhoto(int n) =>
        Jpeg(1, 1, new SKColor((byte)(n & 0xFF), (byte)((n >> 8) & 0xFF), (byte)((n * 53 + 7) & 0xFF)));

    private static byte[] Encode(int width, int height, SKColor colour, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(colour);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    protected static string Format(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
