using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Account;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// <c>PUT</c> and <c>DELETE /api/v1/admin/recipes/{id}/photo</c> over the real API, database, image processor and a real
/// folder: the access matrix, the preconditions (428 / 412), the size and type limits (413 / 415), the upload's effect on the
/// public recipe, the suggestion card and the media route, the removal, the audit rows and the shared upload rate limit.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed partial class AdminRecipePhotoApiTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string OldHex = "0123456789abcdef0123456789abcdef";
    private const string OldKey = "recipes/" + OldHex + ".webp";

    [GeneratedRegex("^/api/v1/media/recipes/[0-9a-f]{32}\\.webp$")]
    private static partial Regex RecipePhotoUrl();

    private SeededRecipe[] _recipes = [];
    private TestUser _admin = null!;
    private string _token = null!;

    private SeededRecipe Recipe => _recipes[0];

    private async Task StartPhotoAsync(
        Action<Dictionary<string, string?>>? settings = null,
        Func<FridgeForkDbContext, SeededRecipe[], Task>? afterSeed = null)
    {
        var values = new Dictionary<string, string?> { ["Storage:RootDirectory"] = StorageRoot };
        settings?.Invoke(values);
        await StartAsync(
            async db =>
            {
                var list = new List<SeededRecipe>();
                foreach (var slug in new[] { "photo-a", "photo-b", "photo-c" })
                {
                    list.Add(await CatalogueSeed.AddRecipeAsync(db, slug, en: TranslationStatus.Reviewed, fi: TranslationStatus.Reviewed));
                }

                _recipes = [.. list];
                if (afterSeed is not null)
                {
                    await afterSeed(db, _recipes);
                }
            },
            values);
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    // ---------------------------------------------------------------- helpers

    private string PhotoPath(Guid? id = null) => $"/api/v1/admin/recipes/{id ?? Recipe.Id}/photo";

    private async Task<string> EtagAsync(Guid? id = null, string? bearer = null)
    {
        using var response = await App.GetAsync($"/api/v1/admin/recipes/{id ?? Recipe.Id}", bearer ?? _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("etag").GetString()!;
    }

    private async Task<HttpResponseMessage> PutPhotoAsync(
        string? bearer,
        byte[] bytes,
        string? ifMatch,
        Guid? id = null,
        string? credit = null,
        string? creditUrl = null,
        string fileName = "photo.png",
        string contentType = "image/png",
        string field = "file")
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, field, fileName);
        if (credit is not null)
        {
            content.Add(new StringContent(credit, Encoding.UTF8), "credit");
        }

        if (creditUrl is not null)
        {
            content.Add(new StringContent(creditUrl, Encoding.UTF8), "creditUrl");
        }

        return await SendPhotoAsync(content, bearer, ifMatch, id);
    }

    private async Task<HttpResponseMessage> SendPhotoAsync(HttpContent content, string? bearer, string? ifMatch, Guid? id = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, PhotoPath(id)) { Content = content };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await App.Client.SendAsync(request, Token);
    }

    private Task<HttpResponseMessage> DeletePhotoAsync(string? bearer, string? ifMatch, Guid? id = null) =>
        App.SendAsync(
            HttpMethod.Delete,
            PhotoPath(id),
            bearer: bearer,
            headers: ifMatch is null ? null : new Dictionary<string, string> { ["If-Match"] = ifMatch });

    /// <summary>A real upload as the admin: 200, the recipe's new body.</summary>
    private async Task<JsonElement> UploadOkAsync(Guid? id = null, string? credit = null, string? creditUrl = null, int size = 80)
    {
        var etag = await EtagAsync(id);
        using var response = await PutPhotoAsync(_token, PngBytes(size, size), etag, id, credit, creditUrl);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task<Recipe> StoredRecipeAsync(Guid? id = null)
    {
        await using var db = Database.CreateDbContext();
        return await db.Recipes.AsNoTracking().SingleAsync(r => r.Id == (id ?? Recipe.Id), Token);
    }

    private static byte[] OversizedJpeg(int bytes)
    {
        var big = new byte[bytes];
        big[0] = 0xFF;
        big[1] = 0xD8;
        big[2] = 0xFF;
        return big;
    }

    private static string KeyOf(JsonElement recipe) => recipe.GetProperty("imageUrl").GetString()!["/api/v1/media/".Length..];

    // ---------------------------------------------------------------- the access matrix

    [Theory]
    [InlineData("guest", HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("pro", HttpStatusCode.Forbidden)]
    [InlineData("premium", HttpStatusCode.Forbidden)]
    [InlineData("companyAdmin", HttpStatusCode.Forbidden)]
    public async Task OnlyAnAdminWithTotp_MayPutOrDeleteAPhoto(string who, HttpStatusCode expected)
    {
        await StartPhotoAsync();
        var etag = await EtagAsync();
        var bearer = await BearerOfAsync(who);

        using var put = await PutPhotoAsync(bearer, PngBytes(), etag);
        using var delete = await DeletePhotoAsync(bearer, etag);

        put.StatusCode.ShouldBe(expected, "PUT");
        delete.StatusCode.ShouldBe(expected, "DELETE");
        StoredFiles().ShouldBeEmpty();
        (await StoredRecipeAsync()).ImageKey.ShouldBeNull();
    }

    private async Task<string?> BearerOfAsync(string who)
    {
        switch (who)
        {
            case "guest":
                return null;
            case "companyAdmin":
                var organization = await App.CreateOrganizationAsync();
                return (await App.LoginAsync(await App.CreateCompanyAdminAsync(organization))).AccessToken;
            default:
                var role = who switch { "pro" => Roles.Pro, "premium" => Roles.Premium, _ => Roles.User };
                return (await App.LoginAsync(await App.CreateUserAsync(role))).AccessToken;
        }
    }

    [Fact]
    public async Task AnAdminWithoutAnAuthenticator_GetsNoSession_SoTheChallengeTokenOpensNothing()
    {
        await StartPhotoAsync();
        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        json.GetProperty("session").ValueKind.ShouldBe(JsonValueKind.Null);
        var challenge = json.GetProperty("challenge").GetProperty("token").GetString()!;

        using var put = await PutPhotoAsync(challenge, PngBytes(), await EtagAsync());
        using var delete = await DeletePhotoAsync(challenge, await EtagAsync());

        put.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        delete.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- upload: the happy path

    [Fact]
    public async Task AnUpload_StoresAWebp_SetsTheCredit_AndReturnsTheRecipeWithItsNewEtag()
    {
        await StartPhotoAsync();
        var before = await EtagAsync();

        using var response = await PutPhotoAsync(_token, PngBytes(300, 150), before, credit: "  Ana   Petrova ", creditUrl: "https://example.test/ana");

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var body = await TestApp.JsonAsync(response);
        response.Headers.ETag?.Tag.ShouldBe(body.GetProperty("etag").GetString());
        body.GetProperty("etag").GetString().ShouldNotBe(before);
        body.GetProperty("hasImage").GetBoolean().ShouldBeTrue();
        body.GetProperty("imageSource").GetString().ShouldBe("uploaded");
        body.GetProperty("imageCredit").GetString().ShouldBe("Ana Petrova");
        body.GetProperty("imageCreditUrl").GetString().ShouldBe("https://example.test/ana");
        var url = body.GetProperty("imageUrl").GetString()!;
        RecipePhotoUrl().IsMatch(url).ShouldBeTrue(url);
        StoredFiles().ShouldHaveSingleItem().ShouldBe(url["/api/v1/media/".Length..]);

        var stored = await StoredRecipeAsync();
        stored.ImageKey.ShouldBe(KeyOf(body));
        stored.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Uploaded);
        stored.ImageAttribution.ShouldBe("Ana Petrova");
        stored.ImageSourceUrl.ShouldBe("https://example.test/ana");
    }

    [Fact]
    public async Task AnUpload_WithNoCredit_StoresNoCredit_AndIgnoresAWhitespaceOnlyOne()
    {
        await StartPhotoAsync();

        var body = await UploadOkAsync();
        using var second = await PutPhotoAsync(_token, PngBytes(70, 70), body.GetProperty("etag").GetString(), credit: "   ");

        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = await StoredRecipeAsync();
        stored.ImageAttribution.ShouldBeNull();
        stored.ImageSourceUrl.ShouldBeNull();
    }

    [Fact]
    public async Task TheMediaRoute_ServesTheUploadAsAnImmutableWebp_NoWiderThan1200()
    {
        await StartPhotoAsync();

        var body = await UploadOkAsync(size: 1500);

        using var media = await App.GetAsync(body.GetProperty("imageUrl").GetString()!);
        media.StatusCode.ShouldBe(HttpStatusCode.OK);
        media.Content.Headers.ContentType?.MediaType.ShouldBe("image/webp");
        media.Header("Cache-Control").ShouldNotBeNull().ShouldContain("immutable");
        using var codec = SKCodec.Create(SKData.CreateCopy(await media.Content.ReadAsByteArrayAsync(Token))).ShouldNotBeNull();
        codec.EncodedFormat.ShouldBe(SKEncodedImageFormat.Webp);
        Math.Max(codec.Info.Width, codec.Info.Height).ShouldBe(1200);
    }

    [Fact]
    public async Task TheUpload_ChangesThePublicRecipe_AndTheSuggestionCard()
    {
        await StartPhotoAsync();
        var fridge = new { items = _recipes.Select(r => new { productId = r.ProductId }) };
        using (var beforeCards = await App.PostAsync("/api/v1/suggestions?lang=en", fridge))
        {
            CardOf(await TestApp.JsonAsync(beforeCards), "photo-a").GetProperty("imageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        var body = await UploadOkAsync(credit: "Ana", creditUrl: "https://example.test/ana");

        var url = body.GetProperty("imageUrl").GetString()!;
        using var recipe = await App.GetAsync("/api/v1/recipes/photo-a?lang=en");
        var publicJson = await TestApp.JsonAsync(recipe);
        publicJson.GetProperty("imageUrl").GetString().ShouldBe(url);
        publicJson.GetProperty("imageCredit").GetProperty("name").GetString().ShouldBe("Ana");
        publicJson.GetProperty("imageCredit").GetProperty("url").GetString().ShouldBe("https://example.test/ana");
        using var cards = await App.PostAsync("/api/v1/suggestions?lang=en", fridge);
        CardOf(await TestApp.JsonAsync(cards), "photo-a").GetProperty("imageUrl").GetString().ShouldBe(url);
    }

    private static JsonElement CardOf(JsonElement suggestions, string slug) =>
        suggestions.GetProperty("recipes").EnumerateArray().Single(r => r.GetProperty("slug").GetString() == slug);

    [Fact]
    public async Task ReplacingAStockPhoto_DeletesTheOldFile_AndTheOldUrlStopsWorking()
    {
        await StartPhotoAsync(afterSeed: async (db, recipes) =>
        {
            Directory.CreateDirectory(Path.Combine(StorageRoot, "recipes"));
            await File.WriteAllBytesAsync(Path.Combine(StorageRoot, "recipes", OldHex + ".webp"), [0x52, 0x49, 0x46, 0x46, 0x10, 0, 0, 0, 0x57, 0x45, 0x42, 0x50], Token);
            await db.Recipes.Where(r => r.Id == recipes[0].Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ImageKey, OldKey)
                .SetProperty(r => r.ImageAttribution, "FoodiesFeed")
                .SetProperty(r => r.ImageSourceUrl, "https://www.foodiesfeed.com/free-food-photo/x")
                .SetProperty(r => r.ImageSearchStatus, RecipeImageSearchStatus.Matched), Token);
        });
        using (var read = await App.GetAsync($"/api/v1/admin/recipes/{Recipe.Id}", _token))
        {
            (await TestApp.JsonAsync(read)).GetProperty("imageSource").GetString().ShouldBe("stock");
        }

        var body = await UploadOkAsync();

        body.GetProperty("imageSource").GetString().ShouldBe("uploaded");
        body.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
        StoredFiles().ShouldHaveSingleItem().ShouldBe(KeyOf(body));
        using var oldMedia = await App.GetAsync("/api/v1/media/" + OldKey);
        oldMedia.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ReplacingAnUpload_DeletesThePreviousUpload()
    {
        await StartPhotoAsync();
        var first = await UploadOkAsync(size: 60);

        var second = await UploadOkAsync(size: 90);

        KeyOf(second).ShouldNotBe(KeyOf(first));
        StoredFiles().ShouldHaveSingleItem().ShouldBe(KeyOf(second));
        using var gone = await App.GetAsync(first.GetProperty("imageUrl").GetString()!);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnUpload_DoesNotTouchAdminEditedAt_OrTheTranslations()
    {
        await StartPhotoAsync();
        var before = await StoredRecipeAsync();
        await using var db = Database.CreateDbContext();
        var translationsBefore = await db.RecipeTranslations.AsNoTracking().Where(t => t.RecipeId == Recipe.Id)
            .Select(t => new { t.Lang, t.Status, t.Title }).OrderBy(t => t.Lang).ToListAsync(Token);

        await UploadOkAsync();

        var after = await StoredRecipeAsync();
        after.AdminEditedAt.ShouldBe(before.AdminEditedAt);
        (await db.RecipeTranslations.AsNoTracking().Where(t => t.RecipeId == Recipe.Id)
            .Select(t => new { t.Lang, t.Status, t.Title }).OrderBy(t => t.Lang).ToListAsync(Token)).ShouldBe(translationsBefore);
    }

    [Fact]
    public async Task AnUpload_IsAudited_WithTheActorTheRecipeAndNoFileBytes()
    {
        await StartPhotoAsync();

        var body = await UploadOkAsync(credit: "Ana");

        var audit = (await App.AuditAsync("recipes.photo.set")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(_admin.Id);
        audit.TargetType.ShouldBe("Recipe");
        audit.TargetId.ShouldBe(Recipe.Id.ToString());
        audit.DetailsJson.ShouldNotBeNull().ShouldContain(KeyOf(body));
        audit.DetailsJson.ShouldContain("Ana");
    }

    [Fact]
    public async Task AUserRecipe_CanGetAPhotoToo()
    {
        await StartPhotoAsync(afterSeed: async (db, recipes) =>
            await db.Recipes.Where(r => r.Id == recipes[0].Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Origin, Origin.User)
                .SetProperty(r => r.Visibility, Visibility.Private), Token));

        var body = await UploadOkAsync();

        body.GetProperty("origin").GetString().ShouldBe("user");
        body.GetProperty("imageSource").GetString().ShouldBe("uploaded");
    }

    // ---------------------------------------------------------------- upload: preconditions and errors

    [Fact]
    public async Task AnUpload_WithoutIfMatch_Is428_AndStoresNothing()
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, PngBytes(), ifMatch: null);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionRequired, "precondition-required");
        StoredFiles().ShouldBeEmpty();
        (await StoredRecipeAsync()).ImageKey.ShouldBeNull();
    }

    [Theory]
    [InlineData("\"garbage\"")]
    [InlineData("W/\"abc\"")]
    public async Task AnUpload_WithAMalformedIfMatch_Is412(string ifMatch)
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, PngBytes(), ifMatch);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUpload_WithAStaleIfMatch_Is412_AndStoresNothing()
    {
        await StartPhotoAsync();
        var stale = await EtagAsync();
        await UploadOkAsync(size: 50);
        var filesAfterFirst = StoredFiles();

        using var response = await PutPhotoAsync(_token, PngBytes(60, 60), stale);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        StoredFiles().ShouldBe(filesAfterFirst);
    }

    [Fact]
    public async Task AnUpload_ForAnUnknownRecipe_Is404()
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, PngBytes(), await EtagAsync(), id: Guid.NewGuid());

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUpload_ForASoftDeletedRecipe_Is409RecipeDeleted()
    {
        await StartPhotoAsync();
        await SoftDeleteAsync();

        using var response = await PutPhotoAsync(_token, PngBytes(), await EtagAsync());

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("recipe-deleted");
        StoredFiles().ShouldBeEmpty();
    }

    private async Task SoftDeleteAsync()
    {
        await using var db = Database.CreateDbContext();
        await db.Recipes.Where(r => r.Id == Recipe.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token);
    }

    [Fact]
    public async Task AFileOverFiveMegabytes_Is413ImageTooLarge_AndStoresNothing()
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, OversizedJpeg((5 * 1024 * 1024) + 1), await EtagAsync(), fileName: "big.jpg", contentType: "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.RequestEntityTooLarge, "payload-too-large");
        problem.GetProperty("code").GetString().ShouldBe("image-too-large");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARequestOverSixMegabytes_Is413ImageTooLarge()
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, OversizedJpeg(7 * 1024 * 1024), await EtagAsync(), fileName: "huge.jpg", contentType: "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.RequestEntityTooLarge, "payload-too-large");
        problem.GetProperty("code").GetString().ShouldBe("image-too-large");
        StoredFiles().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("just some text, not an image", "notes.png", "image/png")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "a.jpg", "image/jpeg")]
    [InlineData("GIF89a\u0001\u0000\u0001\u0000", "a.png", "image/png")]
    public async Task ANonImage_Is415UnsupportedImage_WhateverItsNameOrDeclaredType(string text, string fileName, string contentType)
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, Encoding.UTF8.GetBytes(text), await EtagAsync(), fileName: fileName, contentType: contentType);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.GetProperty("code").GetString().ShouldBe("unsupported-image");
        StoredFiles().ShouldBeEmpty();
        (await StoredRecipeAsync()).ImageKey.ShouldBeNull();
    }

    [Fact]
    public async Task ATruncatedJpeg_Is415InvalidImage()
    {
        await StartPhotoAsync();

        using var response = await PutPhotoAsync(_token, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46], await EtagAsync(), fileName: "a.jpg", contentType: "image/jpeg");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.GetProperty("code").GetString().ShouldBe("invalid-image");
        StoredFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task ABodyThatIsNotAForm_Is415_WithoutAnImageCode()
    {
        await StartPhotoAsync();
        using var json = new StringContent("{}", Encoding.UTF8, "application/json");

        using var response = await SendPhotoAsync(json, _token, await EtagAsync());

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        problem.TryGetProperty("code", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ANonFormBody_FromAGuest_Is401_NotA415()
    {
        await StartPhotoAsync();
        using var json = new StringContent("{}", Encoding.UTF8, "application/json");

        using var response = await SendPhotoAsync(json, null, "\"x\"");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("empty")]
    [InlineData("wrongField")]
    public async Task NoFile_OrAnEmptyOne_Is400_OnTheFileField(string kind)
    {
        await StartPhotoAsync();
        var etag = await EtagAsync();

        using var response = kind switch
        {
            "none" => await SendPhotoAsync(new MultipartFormDataContent { { new StringContent("Ana"), "credit" } }, _token, etag),
            "empty" => await PutPhotoAsync(_token, [], etag),
            _ => await PutPhotoAsync(_token, PngBytes(), etag, field: "picture"),
        };

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["file"]);
        StoredFiles().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("tooLong", null, "credit")]
    [InlineData("Ana‮Petrova", null, "credit")]
    [InlineData("Ana", "http://example.test/ana", "creditUrl")]
    [InlineData("Ana", "https://user:pw@example.test/ana", "creditUrl")]
    [InlineData("Ana", "javascript:alert(1)", "creditUrl")]
    [InlineData(null, "https://example.test/ana", "creditUrl")]
    public async Task ABadCredit_Is400_AndStoresNothing(string? credit, string? creditUrl, string field)
    {
        await StartPhotoAsync();
        credit = credit == "tooLong" ? new string('a', 51) : credit;

        using var response = await PutPhotoAsync(_token, PngBytes(), await EtagAsync(), credit: credit, creditUrl: creditUrl);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe([field]);
        StoredFiles().ShouldBeEmpty();
        (await StoredRecipeAsync()).ImageKey.ShouldBeNull();
    }

    [Fact]
    public async Task UploadsShareTheAvatarRateLimit_PerUser()
    {
        await StartPhotoAsync(settings => settings["RateLimits:Upload:PermitLimit"] = "2");
        using (var avatar = await UploadAvatarAsync(_token, PngBytes(40, 40)))
        {
            avatar.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var first = await UploadOkAsync(size: 50);
        using var third = await PutPhotoAsync(_token, PngBytes(60, 60), first.GetProperty("etag").GetString());

        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
        StoredFiles().Length.ShouldBe(2, "the avatar and the first photo; the refused upload stored nothing");
    }

    // ---------------------------------------------------------------- delete

    [Fact]
    public async Task Remove_ClearsThePhoto_ResetsTheSearchStatus_DeletesTheFile_AndIsAudited()
    {
        await StartPhotoAsync();
        var uploaded = await UploadOkAsync(credit: "Ana", creditUrl: "https://example.test/ana");
        var key = KeyOf(uploaded);

        using var response = await DeletePhotoAsync(_token, uploaded.GetProperty("etag").GetString());

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var body = await TestApp.JsonAsync(response);
        response.Headers.ETag?.Tag.ShouldBe(body.GetProperty("etag").GetString());
        body.GetProperty("imageSource").GetString().ShouldBe("none");
        body.GetProperty("hasImage").GetBoolean().ShouldBeFalse();
        body.GetProperty("imageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
        StoredFiles().ShouldBeEmpty();
        using var media = await App.GetAsync("/api/v1/media/" + key);
        media.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var stored = await StoredRecipeAsync();
        stored.ImageKey.ShouldBeNull();
        stored.ImageAttribution.ShouldBeNull();
        stored.ImageSourceUrl.ShouldBeNull();
        stored.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.NotSearched);
        stored.ImageSearchedAt.ShouldBeNull();

        var audit = (await App.AuditAsync("recipes.photo.remove")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(_admin.Id);
        audit.TargetType.ShouldBe("Recipe");
        audit.TargetId.ShouldBe(Recipe.Id.ToString());
        audit.DetailsJson.ShouldNotBeNull().ShouldContain(key);

        using var publicRecipe = await App.GetAsync("/api/v1/recipes/photo-a?lang=en");
        (await TestApp.JsonAsync(publicRecipe)).GetProperty("imageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Remove_DoesNotTouchAdminEditedAt()
    {
        await StartPhotoAsync();
        var uploaded = await UploadOkAsync();
        var before = await StoredRecipeAsync();

        using var response = await DeletePhotoAsync(_token, uploaded.GetProperty("etag").GetString());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StoredRecipeAsync()).AdminEditedAt.ShouldBe(before.AdminEditedAt);
    }

    [Fact]
    public async Task Remove_AStockPhoto_Works_AndALaterDelete_Is409RecipeHasNoPhoto_WithoutAnAuditRow()
    {
        await StartPhotoAsync(afterSeed: async (db, recipes) =>
            await db.Recipes.Where(r => r.Id == recipes[0].Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ImageKey, OldKey)
                .SetProperty(r => r.ImageSearchStatus, RecipeImageSearchStatus.Matched), Token));
        using var first = await DeletePhotoAsync(_token, await EtagAsync());
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        var etag = (await TestApp.JsonAsync(first)).GetProperty("etag").GetString();

        using var second = await DeletePhotoAsync(_token, etag);

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("recipe-has-no-photo");
        (await App.AuditAsync("recipes.photo.remove")).Count.ShouldBe(1, "the refused delete wrote no audit row");
    }

    [Fact]
    public async Task Remove_WithoutIfMatch_Is428_AndAStaleOneIs412_AndTheFileStays()
    {
        await StartPhotoAsync();
        var stale = await EtagAsync();
        var uploaded = await UploadOkAsync();

        using var missing = await DeletePhotoAsync(_token, null);
        using var old = await DeletePhotoAsync(_token, stale);

        await missing.ShouldBeProblemAsync(HttpStatusCode.PreconditionRequired, "precondition-required");
        await old.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        StoredFiles().ShouldHaveSingleItem().ShouldBe(KeyOf(uploaded));
        (await StoredRecipeAsync()).ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Uploaded);
    }

    [Fact]
    public async Task Remove_ForASoftDeletedRecipe_Is409RecipeDeleted_AndForAnUnknownOne404()
    {
        await StartPhotoAsync();
        await UploadOkAsync();
        await SoftDeleteAsync();

        using var deleted = await DeletePhotoAsync(_token, await EtagAsync());
        using var unknown = await DeletePhotoAsync(_token, await EtagAsync(), Guid.NewGuid());

        var problem = await deleted.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("recipe-deleted");
        await unknown.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }
}
