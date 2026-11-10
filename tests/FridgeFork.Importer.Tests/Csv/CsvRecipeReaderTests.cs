using System.Text;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Csv;

/// <summary>The English CSV reader: RFC 4180 quoting with multi-line fields, and the rows it skips and counts.</summary>
public sealed class CsvRecipeReaderTests : IDisposable
{
    private const string Header = ",Title,Ingredients,Instructions,Image_Name,Cleaned_Ingredients";

    private readonly TempDirectory _dir = new();
    private readonly string _images;

    public CsvRecipeReaderTests()
    {
        _images = _dir.File("images");
        Directory.CreateDirectory(_images);
    }

    public void Dispose() => _dir.Dispose();

    private string WriteCsv(params string[] rows)
    {
        var path = _dir.File("recipes.csv");
        File.WriteAllText(path, string.Join('\n', [Header, .. rows]) + "\n", new UTF8Encoding(false));
        return path;
    }

    private void Photo(string name) => File.WriteAllBytes(Path.Combine(_images, name + ".jpg"), []);

    [Fact]
    public void AMultiLineQuotedField_IsOneRow_WithItsStepsSplitPerLine()
    {
        Photo("tomato_soup");
        var csv = WriteCsv(
            "0,\"Tomato Soup\",\"['2 tomatoes', '1 cup water']\",\"Chop the tomatoes.\nBoil in water.\",tomato_soup,\"x\"");

        var result = CsvRecipeReader.Read(csv, _images, count: 10);

        result.RowsRead.ShouldBe(1);
        result.SkippedNoImage.ShouldBe(0);
        result.Skipped.ShouldBeEmpty();
        var row = result.Rows.ShouldHaveSingleItem();
        row.Index.ShouldBe(0);
        row.Key.ShouldBe("epi:0");
        row.Title.ShouldBe("Tomato Soup");
        row.IngredientLines.ShouldBe(["2 tomatoes", "1 cup water"]);
        row.Steps.ShouldBe(["Chop the tomatoes.", "Boil in water."]);
        row.ImagePath.ShouldBe(Path.Combine(_images, "tomato_soup.jpg"));
    }

    [Fact]
    public void AnImageNameThatIsNotAFile_IsSkipped_AndCounted()
    {
        Photo("tomato_soup");
        // Spreadsheet export artefact: "#NAME?" is not a file name, so there is no photo.
        var csv = WriteCsv(
            "0,\"Tomato Soup\",\"['2 tomatoes']\",\"Boil.\",tomato_soup,\"x\"",
            "1,\"Broken\",\"['1 egg']\",\"Crack it.\",#NAME?,\"x\"");

        var result = CsvRecipeReader.Read(csv, _images, count: 10);

        result.RowsRead.ShouldBe(2);
        result.Rows.Select(r => r.Index).ShouldBe([0]);
        result.SkippedNoImage.ShouldBe(1);
    }

    [Fact]
    public void AnUnparseableIngredientsList_IsSkipped_WithItsReason()
    {
        Photo("soup");
        var csv = WriteCsv("2,\"Soup\",\"not a list\",\"Boil.\",soup,\"x\"");

        var result = CsvRecipeReader.Read(csv, _images, count: 10);

        result.Rows.ShouldBeEmpty();
        result.Skipped["unparseable ingredients list"].ShouldBe(1);
    }

    [Fact]
    public void TheCountLimit_StopsReadingEarly()
    {
        Photo("a");
        Photo("b");
        var csv = WriteCsv(
            "0,\"A\",\"['1 egg']\",\"Boil.\",a,\"x\"",
            "1,\"B\",\"['1 egg']\",\"Boil.\",b,\"x\"");

        var result = CsvRecipeReader.Read(csv, _images, count: 1);

        result.RowsRead.ShouldBe(1);
        result.Rows.Select(r => r.Index).ShouldBe([0]);
    }
}
