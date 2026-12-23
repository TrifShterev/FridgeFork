using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

internal sealed record NutritionReviewFile(NutritionReviewHeader Header, List<NutritionReviewEntry> Recipes);

internal sealed record NutritionReviewHeader(int FormatVersion, DateTime ExportedAtUtc, string Note, int Recipes);

/// <summary>One accepted review: the rules by name and the accepted energy per serving. No reviewer id.</summary>
internal sealed record NutritionReviewEntry(string? ExternalId, List<string>? Rules, decimal? KcalPerServing, DateTime? AcceptedAt);

/// <summary>
/// The file of export-nutrition-reviews / import-nutrition-reviews (recipe review plan section 3.4): the Admin acceptances
/// of flagged recipe nutrition, keyed by Recipe.ExternalId. The database side is
/// <see cref="IRecipeNutritionReviewStore"/>. Writes no AuditLog rows.
/// </summary>
internal static class NutritionReviewTransferFile
{
    public const int FormatVersion = 1;

    public const string HeaderNote = "Admin-accepted recipe nutrition reviews (nutrition recipe review plan), keyed by Recipe.ExternalId.";

    // decimal(9,3)
    private const decimal MaxKcal = 999_999.999m;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "nutrition-reviews.json");

    public static NutritionReviewFile Create(IReadOnlyList<RecipeReviewTransfer> items, DateTime nowUtc)
    {
        var entries = items
            .OrderBy(i => i.ExternalId, StringComparer.Ordinal)
            .Select(i => new NutritionReviewEntry(i.ExternalId, NamesOf(i.Rules), i.KcalPerServing, i.AcceptedAt))
            .ToList();
        return new NutritionReviewFile(new NutritionReviewHeader(FormatVersion, nowUtc, HeaderNote, entries.Count), entries);
    }

    public static byte[] Serialize(NutritionReviewFile file) =>
        new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");

    /// <summary>The entries of a file. The whole file is checked first, so a malformed one writes nothing.</summary>
    /// <exception cref="InvalidDataException">Unsupported version or an unreadable entry.</exception>
    /// <exception cref="JsonException">Not JSON of this shape.</exception>
    public static IReadOnlyList<RecipeReviewTransfer> Deserialize(ReadOnlySpan<byte> utf8)
    {
        // File.ReadAllBytes keeps a byte order mark, which the reader rejects.
        if (utf8.StartsWith(Encoding.UTF8.Preamble))
        {
            utf8 = utf8[Encoding.UTF8.Preamble.Length..];
        }

        var file = JsonSerializer.Deserialize<NutritionReviewFile>(utf8, Json) ?? throw new InvalidDataException("Empty nutrition reviews file.");
        if (file.Header is null || file.Recipes is null)
        {
            throw new InvalidDataException("The nutrition reviews file needs 'header' and 'recipes'.");
        }

        if (file.Header.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported nutrition reviews format version {file.Header.FormatVersion} (expected {FormatVersion}).");
        }

        var items = new List<RecipeReviewTransfer>(file.Recipes.Count);
        for (var index = 0; index < file.Recipes.Count; index++)
        {
            var entry = file.Recipes[index];
            if (entry is null || string.IsNullOrWhiteSpace(entry.ExternalId) || entry.Rules is null
                || entry.KcalPerServing is not { } kcal || Math.Abs(kcal) > MaxKcal || entry.AcceptedAt is not { } acceptedAt)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                    $"Entry {index + 1} ({entry?.ExternalId}) needs externalId, rules, kcalPerServing (at most {MaxKcal}) and acceptedAt."));
            }

            var rules = RecipeReviewRules.None;
            foreach (var name in entry.Rules)
            {
                // By name only: Enum.TryParse would also take numbers and comma lists.
                var match = Enum.GetValues<RecipeReviewRules>().Where(r => string.Equals(r.ToString(), name, StringComparison.Ordinal)).ToList();
                if (match.Count != 1)
                {
                    throw new InvalidDataException($"Entry {index + 1} ({entry.ExternalId}) names an unknown rule '{name}'.");
                }

                rules |= match[0];
            }

            var utc = acceptedAt.Kind switch
            {
                DateTimeKind.Utc => acceptedAt,
                DateTimeKind.Local => acceptedAt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(acceptedAt, DateTimeKind.Utc),
            };
            items.Add(new RecipeReviewTransfer(entry.ExternalId, rules, Math.Round(kcal, 3, MidpointRounding.AwayFromZero), utc));
        }

        return items;
    }

    public static void Print(TextWriter w, RecipeReviewImportResult result, bool dryRun)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Nutrition reviews {(dryRun ? "(dry run, nothing written): would apply" : "imported: applied")} {result.Changed:N0}, unchanged {result.Unchanged:N0}, unknown {result.NotFound.Count:N0}, not calculated {result.NotCalculated.Count:N0}, invalid {result.Invalid.Count:N0}, still needing review {result.StillNeedsReview.Count:N0}."));
        List(w, "unknown recipe", result.NotFound);
        List(w, "not calculated (run calc-nutrition first)", result.NotCalculated);
        List(w, "invalid entry", result.Invalid);
        List(w, "still needs review (the decision does not cover the values here)", result.StillNeedsReview);
    }

    private static void List(TextWriter w, string label, IReadOnlyList<string> ids)
    {
        foreach (var id in ids.Take(20))
        {
            w.WriteLine($"  {label}: {id}");
        }
    }

    private static List<string> NamesOf(RecipeReviewRules rules) =>
        [.. Enum.GetValues<RecipeReviewRules>().Where(r => r != RecipeReviewRules.None && (rules & r) == r).Select(r => r.ToString())];
}
