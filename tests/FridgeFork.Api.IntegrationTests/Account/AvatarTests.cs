using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using SkiaSharp;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Avatars over the real API, the real image processor and a real folder: upload (415 / 413 / 200), the re-encoded WebP the
/// public media route serves, replacing and removing deleting the old file, presets, the media route's refusal of any path
/// trick, and the upload / account rate limits.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class AvatarTests(SqlServerFixture database) : AccountTestBase(database)
{
    [GeneratedRegex("^/api/v1/media/avatars/[0-9a-f]{32}\\.webp$")]
    private static partial Regex AvatarUrl();

    private static string UrlOf(System.Text.Json.JsonElement user) => user.GetProperty("avatar").GetProperty("url").GetString()!;

    // ---------------------------------------------------------------- upload

    [Fact]
    public async Task AValidPng_BecomesAnUploadedAvatar_ServedAs256SquareWebp_WithAnImmutableCache()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var upload = await UploadAvatarAsync(registered.AccessToken, PngBytes(300, 150), "My Photo.PNG");

        upload.StatusCode.ShouldBe(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync(Token));
        var user = await TestApp.JsonAsync(upload);
        user.GetProperty("avatar").GetProperty("kind").GetString().ShouldBe("upload");
        user.GetProperty("avatar").GetProperty("presetId").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        var url = UrlOf(user);
        AvatarUrl().IsMatch(url).ShouldBeTrue(url);
        StoredFiles().ShouldHaveSingleItem().ShouldBe(url["/api/v1/media/".Length..]);

        using var media = await App.GetAsync(url); // public: no token
        media.StatusCode.ShouldBe(HttpStatusCode.OK);
        media.Content.Headers.ContentType?.MediaType.ShouldBe("image/webp");
        media.Header("Cache-Control").ShouldNotBeNull().ShouldContain("immutable");
        media.Header("Cache-Control")!.ShouldContain("max-age=31536000");
        media.Header("X-Content-Type-Options").ShouldBe("nosniff");
        var bytes = await media.Content.ReadAsByteArrayAsync(Token);
        using var codec = SKCodec.Create(SKData.CreateCopy(bytes)).ShouldNotBeNull();
        codec.EncodedFormat.ShouldBe(SKEncodedImageFormat.Webp);
        (codec.Info.Width, codec.Info.Height).ShouldBe((256, 256));

        var me = await MeAsync(registered.AccessToken);
        UrlOf(me).ShouldBe(url);
        me.GetProperty("avatar").GetProperty("kind").GetString().ShouldBe("upload");
        (await StoredUserAsync(registered.UserId)).AvatarImageKey.ShouldBe(url["/api/v1/media/".Length..]);
    }

    [Fact]
    public async Task TheFileSignature_Decides_NotTheNameOrTheDeclaredType()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var png = await UploadAvatarAsync(registered.AccessToken, PngBytes(), "picture.gif", "image/gif");
        using var gif = await UploadAvatarAsync(registered.AccessToken, "GIF89a\u0001\u0000\u0001\u0000"u8.ToArray(), "photo.png", "image/png");

        png.StatusCode.ShouldBe(HttpStatusCode.OK, "a PNG called .gif is a PNG");
        var problem = await gif.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.GetProperty("code").GetString().ShouldBe("unsupported-image");
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("MZ-this-is-not-an-image")]
    public async Task NonImages_Are415UnsupportedImage_AndNothingIsStored(string content)
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var response = await UploadAvatarAsync(registered.AccessToken, Encoding.UTF8.GetBytes(content), "photo.jpg", "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.GetProperty("code").GetString().ShouldBe("unsupported-image");
        StoredFiles().ShouldBeEmpty();
        (await MeAsync(registered.AccessToken)).GetProperty("avatar").GetProperty("kind").GetString().ShouldBe("preset");
    }

    [Fact]
    public async Task ATruncatedJpeg_Is415InvalidImage()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var response = await UploadAvatarAsync(registered.AccessToken, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46], "photo.jpg", "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.GetProperty("code").GetString().ShouldBe("invalid-image");
    }

    [Fact]
    public async Task OverFiveMegabytes_Is413ImageTooLarge_AndNothingIsStored()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        var big = new byte[(5 * 1024 * 1024) + 1];
        big[0] = 0xFF;
        big[1] = 0xD8;
        big[2] = 0xFF;

        using var response = await UploadAvatarAsync(registered.AccessToken, big, "big.jpg", "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.RequestEntityTooLarge, "payload-too-large");
        problem.GetProperty("code").GetString().ShouldBe("image-too-large");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task NoFile_OrAnEmptyFile_Is400Validation()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var empty = await UploadAvatarAsync(registered.AccessToken, [], "empty.png");
        using var wrongField = await UploadAvatarAsync(registered.AccessToken, PngBytes(), "photo.png", "image/png", field: "picture");

        (await empty.ShouldBeValidationProblemAsync()).ShouldBe(["file"]);
        (await wrongField.ShouldBeValidationProblemAsync()).ShouldBe(["file"]);
    }

    [Fact]
    public async Task AGuest_CannotUpload()
    {
        await StartAccountAsync();

        using var response = await UploadAvatarAsync(null, PngBytes());

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUploadWithAnExifOrientation_IsStoredWithoutExif()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        byte[] jpeg;
        using (var bitmap = new SKBitmap(200, 100))
        {
            using var image = SKImage.FromBitmap(bitmap);
            jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90).ToArray();
        }

        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 0x2A, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0,
        ];
        using var response = await UploadAvatarAsync(registered.AccessToken, [.. jpeg.Take(2), .. exif, .. jpeg.Skip(2)], "rotated.jpg", "image/jpeg");

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var stored = await File.ReadAllBytesAsync(Path.Combine(StorageRoot, StoredFiles().Single()), Token);
        Encoding.Latin1.GetString(stored).ShouldNotContain("Exif");
        Encoding.Latin1.GetString(stored).ShouldNotContain("EXIF");
    }

    // ---------------------------------------------------------------- replace, preset, remove

    [Fact]
    public async Task ANewUpload_DeletesThePreviousOne()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        using var first = await UploadAvatarAsync(registered.AccessToken, PngBytes(80, 80));
        var firstUrl = UrlOf(await TestApp.JsonAsync(first));

        using var second = await UploadAvatarAsync(registered.AccessToken, PngBytes(90, 90));

        var secondUrl = UrlOf(await TestApp.JsonAsync(second));
        secondUrl.ShouldNotBe(firstUrl, "every upload gets a new random URL");
        StoredFiles().ShouldHaveSingleItem().ShouldBe(secondUrl["/api/v1/media/".Length..]);
        using var oldImage = await App.GetAsync(firstUrl);
        using var newImage = await App.GetAsync(secondUrl);
        oldImage.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        newImage.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task APreset_ReplacesAnUpload_AndDeletesTheFile()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        using var upload = await UploadAvatarAsync(registered.AccessToken, PngBytes());
        var url = UrlOf(await TestApp.JsonAsync(upload));

        using var preset = await PutAsync("/api/v1/me/avatar/preset", new { presetId = "chef-hat" }, registered.AccessToken);

        preset.StatusCode.ShouldBe(HttpStatusCode.OK);
        var avatar = (await TestApp.JsonAsync(preset)).GetProperty("avatar");
        avatar.GetProperty("kind").GetString().ShouldBe("preset");
        avatar.GetProperty("presetId").GetString().ShouldBe("chef-hat");
        avatar.GetProperty("url").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        StoredFiles().ShouldBeEmpty();
        using var gone = await App.GetAsync(url);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("pizza")]
    [InlineData("Tomato")]
    [InlineData("")]
    [InlineData("../tomato")]
    public async Task AnUnknownPreset_Is400_AndKeepsTheAvatar(string presetId)
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var response = await PutAsync("/api/v1/me/avatar/preset", new { presetId }, registered.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["presetId"]);
        (await MeAsync(registered.AccessToken)).GetProperty("avatar").GetProperty("presetId").GetString().ShouldBe("tomato");
    }

    [Fact]
    public async Task DeletingTheAvatar_GoesBackToTheInitial_AndDeletesTheUpload()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        using var upload = await UploadAvatarAsync(registered.AccessToken, PngBytes());

        using var removed = await DeleteAsync("/api/v1/me/avatar", registered.AccessToken);

        removed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var avatar = (await TestApp.JsonAsync(removed)).GetProperty("avatar");
        avatar.GetProperty("kind").GetString().ShouldBe("none");
        avatar.GetProperty("presetId").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        avatar.GetProperty("url").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        StoredFiles().ShouldBeEmpty();
        var stored = await StoredUserAsync(registered.UserId);
        stored.AvatarImageKey.ShouldBeNull();
        stored.AvatarPresetId.ShouldBeNull();
    }

    [Fact]
    public async Task OneUsersAvatarChange_NeverTouchesAnotherUsersImage()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();
        using var annsUpload = await UploadAvatarAsync(ann.AccessToken, PngBytes());
        var annsUrl = UrlOf(await TestApp.JsonAsync(annsUpload));

        using var bobsPreset = await PutAsync("/api/v1/me/avatar/preset", new { presetId = "egg" }, bob.AccessToken);
        using var bobsRemove = await DeleteAsync("/api/v1/me/avatar", bob.AccessToken);
        using var bobsUpload = await UploadAvatarAsync(bob.AccessToken, PngBytes(70, 70));

        using var annsImage = await App.GetAsync(annsUrl);
        annsImage.StatusCode.ShouldBe(HttpStatusCode.OK);
        StoredFiles().Length.ShouldBe(2);
        UrlOf(await MeAsync(ann.AccessToken)).ShouldBe(annsUrl);
    }

    // ---------------------------------------------------------------- the media route

    [Theory]
    [InlineData("..%2F..%2Fappsettings.json")]
    [InlineData("%2e%2e/%2e%2e/appsettings.json")]
    [InlineData("avatars/..%2f..%2fappsettings.json")]
    [InlineData("avatars%2F..%2F..%2Fappsettings.json")]
    [InlineData("avatars%5C..%5Cappsettings.json")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.webp/../../x")]
    [InlineData("avatars/0123456789ABCDEF0123456789ABCDEF.webp")]
    [InlineData("Avatars/0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.WEBP")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.png")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.webp.tmp")]
    [InlineData("avatars/")]
    [InlineData("secret.txt")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.webp")]   // well formed, unknown
    public async Task AnythingButAKnownKey_Is404_NeverA500_NeverAFile(string key)
    {
        await StartAccountAsync();
        Directory.CreateDirectory(StorageRoot);
        await File.WriteAllTextAsync(Path.Combine(StorageRoot, "secret.txt"), "top secret", Token);

        using var response = await App.GetAsync("/api/v1/media/" + key);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task TheMediaRoute_IsPublic_ForAGuestWhoKnowsTheKey()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();
        using var upload = await UploadAvatarAsync(registered.AccessToken, PngBytes());
        var url = UrlOf(await TestApp.JsonAsync(upload));

        using var guest = await App.GetAsync(url);

        guest.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- limits

    [Fact]
    public async Task Uploads_AreRateLimited_PerUser()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:Upload:PermitLimit"] = "2" });
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();

        using var first = await UploadAvatarAsync(ann.AccessToken, PngBytes(40, 40));
        using var second = await UploadAvatarAsync(ann.AccessToken, PngBytes(41, 41));
        using var third = await UploadAvatarAsync(ann.AccessToken, PngBytes(42, 42));
        using var bobs = await UploadAvatarAsync(bob.AccessToken, PngBytes(43, 43));

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        bobs.StatusCode.ShouldBe(HttpStatusCode.OK, "the limit is per user");
        StoredFiles().Length.ShouldBe(2, "the refused upload stored nothing");
    }

    [Fact]
    public async Task AccountChanges_AreRateLimited_PerUser()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:Account:PermitLimit"] = "3" });
        var ann = await RegisterAsync();

        var statuses = new List<HttpStatusCode>();
        foreach (var preset in new[] { "egg", "lemon", "carrot", "cheese" })
        {
            using var response = await PutAsync("/api/v1/me/avatar/preset", new { presetId = preset }, ann.AccessToken);
            statuses.Add(response.StatusCode);
        }

        statuses.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);
        (await MeAsync(ann.AccessToken)).GetProperty("avatar").GetProperty("presetId").GetString().ShouldBe("carrot");
    }
}
