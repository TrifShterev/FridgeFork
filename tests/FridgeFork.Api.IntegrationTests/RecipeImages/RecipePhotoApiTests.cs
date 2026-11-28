using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Account;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.IntegrationTests.RecipeImages;

/// <summary>
/// The recipe photo over the real API and database: <c>GET /api/v1/recipes/{slug}</c> returns <c>imageUrl</c> and
/// <c>imageCredit</c> only when a stored key and an https credit exist; <c>GET /api/v1/media/recipes/{key}.webp</c> serves
/// the stored file publicly; the background worker stays off under Testing.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class RecipePhotoApiTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string Hex = "0123456789abcdef0123456789abcdef";
    private const string Key = "recipes/" + Hex + ".webp";
    private const string PhotoPage = "https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up";


    /// <summary>A public recipe, both translations reviewed, with the given photo columns.</summary>
    private static Task SeedPhotoAsync(
        FridgeForkDbContext db,
        string slug,
        string? imageKey,
        string? attribution,
        string? sourceUrl,
        RecipeImageSearchStatus status = RecipeImageSearchStatus.Matched) =>
        SeedAsync(db, slug, imageKey, attribution, sourceUrl, status);

    private static async Task SeedAsync(
        FridgeForkDbContext db,
        string slug,
        string? imageKey,
        string? attribution,
        string? sourceUrl,
        RecipeImageSearchStatus status)
    {
        var seeded = await CatalogueSeed.AddRecipeAsync(db, slug, en: TranslationStatus.Reviewed, fi: TranslationStatus.Reviewed, course: Course.Main);
        await db.Recipes.Where(r => r.Id == seeded.Id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.ImageKey, imageKey)
            .SetProperty(r => r.ImageAttribution, attribution)
            .SetProperty(r => r.ImageSourceUrl, sourceUrl)
            .SetProperty(r => r.ImageSearchStatus, status)
            .SetProperty(r => r.ImageSearchedAt, imageKey is null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow), Token);
    }

    private async Task<JsonElement> RecipeAsync(string slug)
    {
        using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang=en");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    // ---------------------------------------------------------------- recipe detail

    [Fact]
    public async Task ARecipeWithAStoredPhoto_AndAnHttpsCredit_ReturnsImageUrlAndImageCredit()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "pizza-photo", Key, "FoodiesFeed", PhotoPage));

        var json = await RecipeAsync("pizza-photo");

        json.GetProperty("imageUrl").GetString().ShouldBe("/api/v1/media/" + Key);
        var credit = json.GetProperty("imageCredit");
        credit.ValueKind.ShouldBe(JsonValueKind.Object);
        credit.GetProperty("name").GetString().ShouldBe("FoodiesFeed");
        credit.GetProperty("url").GetString().ShouldBe(PhotoPage);
    }

    [Fact]
    public async Task AnEnglishCsvPhoto_WithTheKaggleLicenceLink_ReturnsTheCreditNamingTheLicence()
    {
        await StartAsync(seed: db => SeedPhotoAsync(
            db,
            "kaggle-photo",
            Key,
            "Kaggle (CC BY-SA 3.0)",
            "https://creativecommons.org/licenses/by-sa/3.0/"));

        var json = await RecipeAsync("kaggle-photo");

        json.GetProperty("imageUrl").GetString().ShouldBe("/api/v1/media/" + Key);
        var credit = json.GetProperty("imageCredit");
        credit.GetProperty("name").GetString().ShouldBe("Kaggle (CC BY-SA 3.0)");
        credit.GetProperty("url").GetString().ShouldBe("https://creativecommons.org/licenses/by-sa/3.0/");
    }

    [Fact]
    public async Task ARecipeWithoutAPhoto_HasNullImageUrlAndNullImageCredit_EvenWithACreditOnRecord()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "no-photo", null, "FoodiesFeed", PhotoPage, RecipeImageSearchStatus.NoMatch));

        var json = await RecipeAsync("no-photo");

        json.GetProperty("imageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task APhotoWithoutAnHttpsSource_KeepsTheImage_ButDropsTheCredit()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "http-source", Key, "FoodiesFeed", "http://www.foodiesfeed.com/free-food-photo/x"));

        var json = await RecipeAsync("http-source");

        json.GetProperty("imageUrl").GetString().ShouldBe("/api/v1/media/" + Key);
        json.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task APhotoWithoutAnAttribution_HasNoCredit()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "no-attribution", Key, null, PhotoPage));

        var json = await RecipeAsync("no-attribution");

        json.GetProperty("imageUrl").GetString().ShouldBe("/api/v1/media/" + Key);
        json.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AMalformedStoredKey_NeverBecomesAnImageUrl()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "bad-key", "recipes/../../appsettings.json", "FoodiesFeed", PhotoPage));

        var json = await RecipeAsync("bad-key");

        json.GetProperty("imageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("imageCredit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ARecipeWithoutAPhoto_StillLoads_WithItsCourse()
    {
        await StartAsync(seed: db => SeedPhotoAsync(db, "plain-recipe", null, null, null, RecipeImageSearchStatus.NotSearched));

        var json = await RecipeAsync("plain-recipe");

        json.GetProperty("course").GetString().ShouldBe("main");
    }

    // ---------------------------------------------------------------- media route

    [Fact]
    public async Task AStoredRecipePhoto_IsServedPublicly_AsAnImmutableWebp()
    {
        var bytes = new byte[] { 0x52, 0x49, 0x46, 0x46, 0x10, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50 };
        Directory.CreateDirectory(Path.Combine(StorageRoot, "recipes"));
        await File.WriteAllBytesAsync(Path.Combine(StorageRoot, "recipes", Hex + ".webp"), bytes, Token);
        await StartAsync(
            seed: db => SeedPhotoAsync(db, "served-photo", Key, "FoodiesFeed", PhotoPage),
            settings: new Dictionary<string, string?> { ["Storage:RootDirectory"] = StorageRoot });

        using var response = await App.GetAsync("/api/v1/media/" + Key);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("image/webp");
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("immutable");
        (await response.Content.ReadAsByteArrayAsync(Token)).ShouldBe(bytes);
    }

    [Theory]
    [InlineData("recipes/" + Hex + ".webp.tmp")]
    [InlineData("recipes/" + Hex + ".jpg")]
    [InlineData("recipes/..%2F..%2Fsecret.txt")]
    [InlineData("recipes/0123456789ABCDEF0123456789ABCDEF.webp")]
    [InlineData("recipes/" + Hex + "0.webp")]
    public async Task AnythingButAWellFormedRecipeKey_IsNotFound(string key)
    {
        Directory.CreateDirectory(StorageRoot);
        await File.WriteAllTextAsync(Path.Combine(StorageRoot, "secret.txt"), "top secret", Token);
        await StartAsync(settings: new Dictionary<string, string?> { ["Storage:RootDirectory"] = StorageRoot });

        using var response = await App.GetAsync("/api/v1/media/" + key);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AWellFormedRecipeKeyWithNoFile_IsNotFound_NotAServerError()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Storage:RootDirectory"] = StorageRoot });

        using var response = await App.GetAsync("/api/v1/media/" + Key);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- worker under Testing

    [Fact]
    public async Task UnderTesting_TheBackfillWorkerIsOff_AndThePendingRecipeIsLeftAlone()
    {
        await StartAsync(
            seed: db => SeedPhotoAsync(db, "pending-under-testing", null, null, null, RecipeImageSearchStatus.NotSearched),
            settings: new Dictionary<string, string?> { ["Storage:RootDirectory"] = StorageRoot });

        App.Factory.Services.GetRequiredService<IOptions<RecipeImageOptions>>().Value.Enabled.ShouldBeFalse();
        using (var health = await App.GetAsync("/health/ready"))
        {
            health.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Give a (wrongly) enabled worker the chance to act: it would download first, so a file or a status change would show here.
        await Task.Delay(TimeSpan.FromMilliseconds(300), Token);
        StoredFiles().ShouldBeEmpty();
        await using var db = Database.CreateDbContext();
        var recipe = await db.Recipes.AsNoTracking().SingleAsync(r => r.Slug == "pending-under-testing", Token);
        recipe.ImageKey.ShouldBeNull();
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.NotSearched);
    }
}
