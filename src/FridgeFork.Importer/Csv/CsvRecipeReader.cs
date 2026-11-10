using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation;
using Microsoft.VisualBasic.FileIO;

namespace FridgeFork.Importer.Csv;

/// <summary>One usable row of the English CSV: cleaned text and the photo file that exists on disk.</summary>
internal sealed record CsvRecipeRow(
    int Index,
    string Title,
    IReadOnlyList<string> IngredientLines,
    IReadOnlyList<string> Steps,
    string ImageName,
    string ImagePath)
{
    public const string ExternalIdPrefix = "epi:";

    /// <summary>The recipe's <c>ExternalId</c> and its correlation key for the AI ports ("epi:" + the CSV row index).</summary>
    public string Key => ExternalIdPrefix + Index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Hash of everything the structurer sees: a changed row is structured again.</summary>
    public string InputHash => CsvText.Hash([Title, ImageName], IngredientLines, Steps);
}

/// <summary>What reading the first rows of the CSV produced. <c>Skipped</c> maps a reason to its row count.</summary>
internal sealed record CsvReadResult(IReadOnlyList<CsvRecipeRow> Rows, int RowsRead, int SkippedNoImage, IReadOnlyDictionary<string, int> Skipped);

/// <summary>
/// Reads "Food Ingredients and Recipe Dataset with Image Name Mapping.csv": header <c>,Title,Ingredients,Instructions,Image_Name,Cleaned_Ingredients</c>
/// (first column = row index), RFC 4180 quoting with multi-line fields. A row without an existing photo file
/// (for example Image_Name "#NAME?") is skipped and counted.
/// </summary>
internal static class CsvRecipeReader
{
    public static CsvReadResult Read(string csvPath, string imagesDirectory, int count)
    {
        var rows = new List<CsvRecipeRow>();
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var noImage = 0;
        var read = 0;

        void Skip(string reason) => skipped[reason] = skipped.GetValueOrDefault(reason) + 1;

        using var parser = new TextFieldParser(csvPath, new UTF8Encoding(false));
        parser.TextFieldType = FieldType.Delimited;
        parser.SetDelimiters(",");
        parser.HasFieldsEnclosedInQuotes = true;
        parser.TrimWhiteSpace = false;

        if (!parser.EndOfData)
        {
            parser.ReadFields(); // header
        }

        var seen = new HashSet<int>();
        while (!parser.EndOfData && read < count)
        {
            string[]? fields;
            try
            {
                fields = parser.ReadFields();
            }
            catch (MalformedLineException)
            {
                read++;
                Skip("malformed CSV line");
                continue;
            }

            read++;
            if (fields is null || fields.Length < 5)
            {
                Skip("too few columns");
                continue;
            }

            if (!int.TryParse(fields[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                Skip("bad row index");
                continue;
            }

            if (!seen.Add(index))
            {
                Skip("duplicate row index");
                continue;
            }

            var imageName = fields[4].Trim();
            var imagePath = ResolveImage(imagesDirectory, imageName);
            if (imagePath is null)
            {
                noImage++;
                continue;
            }

            var title = CsvText.Truncate(CsvText.CleanLine(fields[1]), TranslationLimits.MaxTitleLength);
            if (title.Length == 0)
            {
                Skip("empty title");
                continue;
            }

            var lines = CsvText.ParsePythonStringList(fields[2]);
            if (lines is null)
            {
                Skip("unparseable ingredients list");
                continue;
            }

            var cleanLines = lines
                .Select(CsvText.CleanLine)
                .Where(l => l.Length > 0)
                .Select(l => CsvText.Truncate(l, RecipeStructuringLimits.MaxIngredientLineLength))
                .ToList();
            if (cleanLines.Count == 0)
            {
                Skip("no ingredient lines");
                continue;
            }

            if (cleanLines.Count > RecipeStructuringLimits.MaxIngredientLines)
            {
                Skip("more than 60 ingredient lines");
                continue;
            }

            var steps = CsvText.NormalizeSteps(fields[3]);
            if (steps.Count == 0)
            {
                Skip("no instructions");
                continue;
            }

            rows.Add(new CsvRecipeRow(index, title, cleanLines, steps, imageName, imagePath));
        }

        return new CsvReadResult(rows, read, noImage, skipped);
    }

    /// <summary>The JPG of an image name, or null when the name is empty, unsafe or the file is missing.</summary>
    private static string? ResolveImage(string imagesDirectory, string imageName)
    {
        if (imageName.Length == 0
            || imageName.Contains('/', StringComparison.Ordinal)
            || imageName.Contains('\\', StringComparison.Ordinal)
            || imageName.Contains("..", StringComparison.Ordinal)
            || imageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        var path = Path.Combine(imagesDirectory, imageName + ".jpg");
        return File.Exists(path) ? path : null;
    }
}
