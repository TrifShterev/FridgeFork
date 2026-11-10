using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Tests.Loading;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace FridgeFork.Importer.Tests.Csv;

/// <summary>
/// The English CSV photo stage against a real SQL Server (Testcontainers) and a real file store under a temp folder:
/// a JPEG becomes a WebP with the Kaggle CC BY-SA credit, a second run changes nothing, and a GIF named .jpg is rejected.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CsvPhotoStageTests(ImporterDatabaseFixture database) : IAsyncLifetime, IDisposable
{
    private const string Attribution = "Kaggle (CC BY-SA 3.0)";
    private const string AttributionUrl = "https://creativecommons.org/licenses/by-sa/3.0/";
    private const int Index = 5;
    private const string ExternalId = "epi:5";

    private readonly TempDirectory _dir = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _dir.Dispose();

    private string ImagesDirectory => _dir.File("images");

    private string StoreDirectory => _dir.File("store");

    // ---------------------------------------------------------------- helpers

    private static byte[] TinyJpeg()
    {
        using var bitmap = new SKBitmap(64, 48);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.OrangeRed);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>A GIF89a file given a .jpg name: the signature decides, not the name.</summary>
    private static byte[] GifDisguisedAsJpeg() =>
        [.. "GIF89a"u8.ToArray(), 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B];

    private string WritePhoto(byte[] bytes)
    {
        Directory.CreateDirectory(ImagesDirectory);
        var path = Path.Combine(ImagesDirectory, "photo" + Index + ".jpg");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task SeedRecipeAsync()
    {
        // The English source of an epi: recipe, loaded the way the importer loads it (EN is the Source).
        var mapped = Make.Recipe(Index, ["ориз", "лук"], notes: ["ORIGINAL-NOTE-" + Index, null]) with { ExternalId = ExternalId };
        var loadable = new LoadableRecipe(
            mapped,
            new RecipeContent($"Български {Index}", null, ["Bulgarian step 1", "Bulgarian step 2"], ["бележка"]),
            new RecipeContent("Lemon Pasta Epicurious", "Bright and quick.", ["Boil the pasta.", "Toss with lemon."], ["zest"]),
            new RecipeContent($"Suomi {Index}", "Kuvaus", ["Keitä.", "Sekoita."], ["sitruuna"]),
            Course.Main,
            "italian",
            Difficulty.Easy);

        await using var db = database.CreateDbContext();
        await new CatalogueLoader(db, TextWriter.Null, Language.En)
            .LoadAsync(CatalogueLoaderTests.Products(), [loadable], TestContext.Current.CancellationToken);
    }

    private CsvRecipeRow Row(string imagePath) =>
        new(Index, "Lemon Pasta Epicurious", ["1 egg"], ["Boil."], "photo" + Index, imagePath);

    private async Task<PhotoStageResult> RunStageAsync(string imagePath, TextWriter? log = null)
    {
        await using var db = database.CreateDbContext();
        return await CsvPhotoStage.RunAsync(
            db,
            new Dictionary<string, CsvRecipeRow>(StringComparer.Ordinal) { [ExternalId] = Row(imagePath) },
            new SkiaImageProcessor(),
            new FileSystemImageStore(StoreDirectory),
            log ?? TextWriter.Null,
            TestContext.Current.CancellationToken);
    }

    private async Task<Recipe> RecipeAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.AsNoTracking().SingleAsync(r => r.ExternalId == ExternalId, TestContext.Current.CancellationToken);
    }

    private int StoredFileCount() =>
        Directory.Exists(StoreDirectory) ? Directory.GetFiles(StoreDirectory, "*", SearchOption.AllDirectories).Length : 0;

    // ---------------------------------------------------------------- tests

    [Fact]
    public async Task AJpegPhoto_IsStored_AndTheRecipeGetsTheKaggleCreditLinkingTheLicence()
    {
        await SeedRecipeAsync();
        var path = WritePhoto(TinyJpeg());

        var result = await RunStageAsync(path);

        result.ShouldBe(new PhotoStageResult(Pending: 1, Stored: 1, Failed: 0, MissingFile: 0));
        var recipe = await RecipeAsync();
        recipe.ImageKey.ShouldNotBeNull().ShouldStartWith("recipes/");
        recipe.ImageKey.ShouldEndWith(".webp");
        File.Exists(Path.Combine(StoreDirectory, recipe.ImageKey.Replace('/', Path.DirectorySeparatorChar))).ShouldBeTrue();
        recipe.ImageSearchStatus.ShouldBe(RecipeImageSearchStatus.Matched);
        recipe.ImageAttribution.ShouldBe(Attribution);
        recipe.ImageSourceUrl.ShouldBe(AttributionUrl);
        recipe.ImageSearchedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task ARerun_LeavesTheStoredPhotoAndItsCredit_Alone()
    {
        await SeedRecipeAsync();
        var path = WritePhoto(TinyJpeg());
        await RunStageAsync(path);
        var first = await RecipeAsync();
        var filesAfterFirstRun = StoredFileCount();

        var second = await RunStageAsync(path);

        second.ShouldBe(new PhotoStageResult(Pending: 0, Stored: 0, Failed: 0, MissingFile: 0));
        var recipe = await RecipeAsync();
        recipe.ImageKey.ShouldBe(first.ImageKey);
        recipe.ImageAttribution.ShouldBe(Attribution);
        recipe.ImageSourceUrl.ShouldBe(AttributionUrl);
        StoredFileCount().ShouldBe(filesAfterFirstRun);
    }

    [Fact]
    public async Task AGifNamedAsAJpg_IsRejected_CountedAsFailed_AndLeavesNoCredit()
    {
        await SeedRecipeAsync();
        var path = WritePhoto(GifDisguisedAsJpeg());
        var log = new StringWriter();

        var result = await RunStageAsync(path, log);

        result.ShouldBe(new PhotoStageResult(Pending: 1, Stored: 0, Failed: 1, MissingFile: 0));
        log.ToString().ShouldContain("rejected (UnsupportedType)");
        var recipe = await RecipeAsync();
        recipe.ImageKey.ShouldBeNull();
        recipe.ImageAttribution.ShouldBeNull();
        recipe.ImageSourceUrl.ShouldBeNull();
        recipe.ImageSearchStatus.ShouldNotBe(RecipeImageSearchStatus.Matched);
        StoredFileCount().ShouldBe(0);
    }
}
