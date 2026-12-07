using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The reviewed allergen file (db/catalogue/allergens.json): header plus one entry per Confirmed product, keyed by Product.ExternalId.</summary>
internal sealed record AllergenFile(AllergenFileHeader Header, List<AllergenFileProduct> Products);

internal sealed record AllergenFileHeader(int FormatVersion, DateTime ExportedAtUtc, string Note, int Products);

/// <summary>One Confirmed product. <c>Allergens</c> holds AllergenCode codes (empty = reviewed, contains none). No reviewer id: it is personal data.</summary>
internal sealed record AllergenFileProduct(string ExternalId, List<string> Allergens, DateTime? ReviewedAt);

/// <summary>Counts of an import-allergens run.</summary>
internal sealed class AllergenImportSummary
{
    public int Applied;
    public int Unchanged;
    public int Unknown;
    public int Invalid;
    public List<string> UnknownIds { get; } = [];
    public List<string> Conflicts { get; } = [];
    public List<string> InvalidIds { get; } = [];

    public void Print(TextWriter w, bool dryRun)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Allergens {(dryRun ? "(dry run, nothing written)" : "imported")}: {(dryRun ? "would apply" : "applied")} {Applied:N0}, unchanged {Unchanged:N0}, conflicts {Conflicts.Count:N0}, unknown ExternalIds {Unknown:N0}, invalid entries {Invalid:N0}."));
        Lines(w, "conflict (already Confirmed with different allergens, kept)", Conflicts);
        Lines(w, "unknown ExternalId (skipped)", UnknownIds);
        Lines(w, "invalid entry (skipped)", InvalidIds);
    }

    private static void Lines(TextWriter w, string label, List<string> items)
    {
        foreach (var item in items.Take(20))
        {
            w.WriteLine($"  {label}: {item}");
        }

        if (items.Count > 20)
        {
            w.WriteLine($"  ... and {items.Count - 20:N0} more {label.Split(' ')[0]}.");
        }
    }
}

/// <summary>Mapping, serialization, export and import of reviewed allergens. Import writes no AuditLog rows (the file in git is the record).</summary>
internal static class AllergenTransfer
{
    public const int FormatVersion = 1;

    public const string HeaderNote =
        "Reviewed (Confirmed) product allergens of the generic catalogue product, EU Annex II codes, keyed by Product.ExternalId. "
        + "An empty list means reviewed and contains no allergen. Drafts are never exported.";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "allergens.json");

    public static byte[] Serialize(AllergenFile file)
    {
        var text = JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        return new UTF8Encoding(false).GetBytes(text);
    }

    public static AllergenFile Deserialize(ReadOnlySpan<byte> utf8)
    {
        var file = JsonSerializer.Deserialize<AllergenFile>(utf8, Json) ?? throw new InvalidDataException("Empty allergens file.");
        if (file.Header.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported allergens format version {file.Header.FormatVersion} (expected {FormatVersion}).");
        }

        return file;
    }

    public static async Task<(AllergenFile File, int SkippedNoExternalId)> ExportAsync(FridgeForkDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var rows = await db.Products.AsNoTracking()
            .Where(p => p.AllergenStatus == ClassificationStatus.Confirmed)
            .Select(p => new { p.ExternalId, p.Allergens, p.AllergensReviewedAt })
            .ToListAsync(ct);
        var skipped = rows.Count(r => string.IsNullOrWhiteSpace(r.ExternalId));
        var products = rows
            .Where(r => !string.IsNullOrWhiteSpace(r.ExternalId))
            .OrderBy(r => r.ExternalId, StringComparer.Ordinal)
            .Select(r => new AllergenFileProduct(r.ExternalId!, [.. ClassificationVocabulary.AllergenCode.ToCodes(r.Allergens)], r.AllergensReviewedAt))
            .ToList();
        return (new AllergenFile(new AllergenFileHeader(FormatVersion, nowUtc, HeaderNote, products.Count), products), skipped);
    }

    public static async Task<AllergenImportSummary> ImportAsync(FridgeForkDbContext db, AllergenFile file, bool dryRun, DateTime nowUtc, CancellationToken ct)
    {
        const int batchSize = 200;
        var summary = new AllergenImportSummary();
        foreach (var batch in file.Products.Where(p => !string.IsNullOrWhiteSpace(p.ExternalId)).Chunk(batchSize))
        {
            var ids = batch.Select(b => b.ExternalId).ToList();
            var byId = (await db.Products.Where(p => p.ExternalId != null && ids.Contains(p.ExternalId)).ToListAsync(ct))
                .ToDictionary(p => p.ExternalId!, StringComparer.Ordinal);

            foreach (var entry in batch)
            {
                if (!TryParse(entry, out var wanted))
                {
                    summary.Invalid++;
                    summary.InvalidIds.Add(entry.ExternalId);
                    continue;
                }

                if (!byId.TryGetValue(entry.ExternalId, out var product))
                {
                    summary.Unknown++;
                    summary.UnknownIds.Add(entry.ExternalId);
                    continue;
                }

                if (product.AllergenStatus == ClassificationStatus.Confirmed)
                {
                    if (product.Allergens == wanted)
                    {
                        summary.Unchanged++;
                    }
                    else
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: database [{string.Join(",", ClassificationVocabulary.AllergenCode.ToCodes(product.Allergens))}] vs file [{string.Join(",", entry.Allergens)}]");
                    }

                    continue;
                }

                product.ConfirmAllergens(wanted, null, entry.ReviewedAt ?? nowUtc);
                product.UpdatedAt = nowUtc;
                summary.Applied++;
            }

            if (dryRun)
            {
                db.ChangeTracker.Clear();
            }
            else if (db.ChangeTracker.HasChanges())
            {
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        return summary;
    }

    private static bool TryParse(AllergenFileProduct entry, out Allergen allergens)
    {
        allergens = Allergen.None;
        foreach (var code in entry.Allergens ?? [])
        {
            if (!ClassificationVocabulary.AllergenCode.TryParse(code, out var flag))
            {
                return false;
            }

            allergens |= flag;
        }

        allergens = AllergenRules.Normalize(allergens);
        return AllergenRules.IsValid(allergens);
    }

    public static async Task WriteFileAsync(string path, AllergenFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllBytesAsync(path, Serialize(file), ct);
    }

    public static async Task<AllergenFile> ReadFileAsync(string path, CancellationToken ct) =>
        Deserialize(await File.ReadAllBytesAsync(path, ct));
}
