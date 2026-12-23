using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

internal sealed record DishTypeFile(DishTypeHeader Header, List<DishTypeEntry> Recipes);

internal sealed record DishTypeHeader(int FormatVersion, DateTime ExportedAtUtc, string Note, int Recipes);

internal sealed record DishTypeEntry(string ExternalId, string DishType, string Source, string? Confidence);

internal sealed class DishTypeImportSummary
{
    public int Applied;
    public int Unchanged;
    public int Kept;
    public int Unknown;
    public List<string> Problems { get; } = [];

    public void Print(TextWriter w, bool dryRun)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Dish types {(dryRun ? "(dry run, nothing written): would apply" : "imported: applied")} {Applied:N0}, unchanged {Unchanged:N0}, kept the database label {Kept:N0}, unknown {Unknown:N0}."));
        foreach (var line in Problems.Take(20))
        {
            w.WriteLine("  " + line);
        }
    }
}

/// <summary>
/// export-dish-types / import-dish-types: the Ai and Admin dish types of catalogue recipes, keyed by Recipe.ExternalId (Rule labels are
/// re-derived by classify-dish-types). Writes no AuditLog rows.
/// </summary>
internal static class DishTypeTransfer
{
    public const int FormatVersion = 1;

    public const string HeaderNote = "AI and admin recipe dish types (final-weight plan section 2.4), keyed by Recipe.ExternalId. Rule labels are not exported.";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "dish-types.json");

    public static byte[] Serialize(DishTypeFile file) =>
        new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");

    public static DishTypeFile Deserialize(ReadOnlySpan<byte> utf8)
    {
        var file = JsonSerializer.Deserialize<DishTypeFile>(utf8, Json) ?? throw new InvalidDataException("Empty dish types file.");
        if (file.Header.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported dish types format version {file.Header.FormatVersion} (expected {FormatVersion}).");
        }

        return file;
    }

    public static async Task<DishTypeFile> ExportAsync(FridgeForkDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var rows = await db.Recipes.AsNoTracking()
            .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && r.DeletedAt == null && r.DishType != null
                && (r.DishTypeSource == LabelSource.Ai || r.DishTypeSource == LabelSource.Admin))
            .Select(r => new { r.ExternalId, r.DishType, r.DishTypeSource, r.DishTypeConfidence })
            .ToListAsync(ct);
        var entries = rows
            .OrderBy(r => r.ExternalId, StringComparer.Ordinal)
            .Select(r => new DishTypeEntry(r.ExternalId!, r.DishType!.Value.ToString(), r.DishTypeSource!.Value.ToString(), r.DishTypeConfidence?.ToString()))
            .ToList();
        return new DishTypeFile(new DishTypeHeader(FormatVersion, nowUtc, HeaderNote, entries.Count), entries);
    }

    public static async Task<DishTypeImportSummary> ImportAsync(FridgeForkDbContext db, DishTypeFile file, bool dryRun, DateTime nowUtc, CancellationToken ct)
    {
        var summary = new DishTypeImportSummary();
        foreach (var batch in file.Recipes.Where(e => !string.IsNullOrWhiteSpace(e.ExternalId)).Chunk(500))
        {
            var ids = batch.Select(e => e.ExternalId).ToList();
            var recipes = await db.Recipes
                .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && ids.Contains(r.ExternalId) && r.DeletedAt == null)
                .ToDictionaryAsync(r => r.ExternalId!, StringComparer.Ordinal, ct);
            var changed = new List<Guid>();
            foreach (var entry in batch)
            {
                if (!recipes.TryGetValue(entry.ExternalId, out var recipe))
                {
                    summary.Unknown++;
                    summary.Problems.Add("unknown recipe " + entry.ExternalId);
                    continue;
                }

                if (!Enum.TryParse<DishType>(entry.DishType, out var type) || !Enum.IsDefined(type) || !Enum.TryParse<LabelSource>(entry.Source, out var source))
                {
                    summary.Unknown++;
                    summary.Problems.Add($"unreadable label of {entry.ExternalId}: {entry.DishType}/{entry.Source}");
                    continue;
                }

                LabelConfidence? confidence = Enum.TryParse<LabelConfidence>(entry.Confidence, out var c) ? c : null;
                var current = new Label<DishType>(recipe.DishType, recipe.DishTypeSource, recipe.DishTypeConfidence);
                var incoming = Label<DishType>.Of(type, source, confidence);
                var next = LabelPolicy.AfterImport(current, incoming);
                if (next == current)
                {
                    if (current == incoming)
                    {
                        summary.Unchanged++;
                    }
                    else
                    {
                        summary.Kept++;
                        summary.Problems.Add($"kept {entry.ExternalId}: database {current.Value} ({current.Source}) vs file {type} ({source})");
                    }

                    continue;
                }

                recipe.DishType = next.Value;
                recipe.DishTypeSource = next.Source;
                recipe.DishTypeConfidence = next.Confidence;
                changed.Add(recipe.Id);
                summary.Applied++;
            }

            if (!dryRun && changed.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                await db.RecipeNutrition
                    .Where(n => changed.Contains(n.RecipeId))
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true).SetProperty(n => n.StaleSince, nowUtc), ct);
            }

            db.ChangeTracker.Clear();
        }

        return summary;
    }

    public static async Task WriteFileAsync(string path, DishTypeFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllBytesAsync(path, Serialize(file), ct);
    }

    public static async Task<DishTypeFile> ReadFileAsync(string path, CancellationToken ct) =>
        Deserialize(await File.ReadAllBytesAsync(path, ct));
}
