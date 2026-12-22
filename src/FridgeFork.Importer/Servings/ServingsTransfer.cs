using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Servings;

/// <summary>The verified-servings file (db/catalogue/servings.json), keyed by <c>Recipe.ExternalId</c>. <c>Was</c> is the value before the correction, when known.</summary>
internal sealed record ServingsFile(int FormatVersion, int Count, List<ServingsFileEntry> Recipes);

internal sealed record ServingsFileEntry(string ExternalId, int Servings, string Source, int? Was);

/// <summary>
/// <c>export-servings</c> / <c>import-servings</c> (nutrition plan section 5.6): carry the servings that were verified, taken from the text or
/// corrected between databases, so production gets the same values without paying again. Deterministic, no timestamps.
/// </summary>
internal static class ServingsTransfer
{
    private static readonly ServingsSource[] Carried = [ServingsSource.SourceText, ServingsSource.AiVerified, ServingsSource.AiCorrected];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "servings.json");

    public static async Task<ServingsFile> ExportAsync(FridgeForkDbContext db, ServingsStaging staging, CancellationToken ct)
    {
        var was = staging.Answers.LoadAll();
        var rows = await db.Recipes.AsNoTracking()
            .Where(r => r.ExternalId != null && Carried.Contains(r.ServingsSource) && r.DeletedAt == null
                && (r.ContentSource == ContentSource.Kaggle || r.ContentSource == ContentSource.Gotvach))
            .Select(r => new { ExternalId = r.ExternalId!, r.BaseServings, r.ServingsSource })
            .ToListAsync(ct);
        var entries = rows
            .OrderBy(r => r.ExternalId, StringComparer.Ordinal)
            .Select(r => new ServingsFileEntry(r.ExternalId, r.BaseServings, r.ServingsSource.ToString(), was.TryGetValue(r.ExternalId, out var a) ? a.Current : null))
            .ToList();
        return new ServingsFile(1, entries.Count, entries);
    }

    public static async Task WriteFileAsync(string path, ServingsFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(file, Json) + "\n", new UTF8Encoding(false), ct);
    }

    public sealed record ImportSummary(int Entries, int Updated, int Unchanged, int Unknown, int SkippedAdmin, int Invalid);

    public static async Task<ImportSummary> ImportAsync(FridgeForkDbContext db, string path, bool dryRun, CancellationToken ct)
    {
        var file = JsonSerializer.Deserialize<ServingsFile>(await File.ReadAllTextAsync(path, Encoding.UTF8, ct), Json)
            ?? throw new InvalidOperationException($"{path} is empty.");
        var updated = 0;
        var unchanged = 0;
        var unknown = 0;
        var skipped = 0;
        var invalid = 0;
        var now = DateTime.UtcNow;

        foreach (var chunk in file.Recipes.Chunk(ServingsApplyStage.BatchSize))
        {
            var keys = chunk.Select(e => e.ExternalId).ToList();
            var recipes = await db.Recipes
                .Where(r => r.ExternalId != null && keys.Contains(r.ExternalId) && (r.ContentSource == ContentSource.Kaggle || r.ContentSource == ContentSource.Gotvach))
                .ToDictionaryAsync(r => r.ExternalId!, StringComparer.Ordinal, ct);
            var changedIds = new List<Guid>();
            foreach (var entry in chunk)
            {
                if (!Enum.TryParse<ServingsSource>(entry.Source, ignoreCase: false, out var source) || !Carried.Contains(source) || entry.Servings is < 1 or > 50)
                {
                    invalid++;
                    continue;
                }

                if (!recipes.TryGetValue(entry.ExternalId, out var recipe))
                {
                    unknown++;
                    continue;
                }

                if (recipe.AdminEditedAt is not null || recipe.ServingsSource == ServingsSource.Admin)
                {
                    skipped++;
                    continue;
                }

                if (recipe.BaseServings == entry.Servings && recipe.ServingsSource == source)
                {
                    unchanged++;
                    continue;
                }

                updated++;
                if (dryRun)
                {
                    continue;
                }

                if (recipe.BaseServings != entry.Servings)
                {
                    changedIds.Add(recipe.Id);
                }

                recipe.BaseServings = entry.Servings;
                recipe.ServingsSource = source;
                recipe.UpdatedAt = now;
            }

            if (dryRun)
            {
                continue;
            }

            await db.SaveChangesAsync(ct);
            if (changedIds.Count > 0)
            {
                await db.RecipeNutrition
                    .Where(n => changedIds.Contains(n.RecipeId))
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true).SetProperty(n => n.StaleSince, now), ct);
            }

            db.ChangeTracker.Clear();
        }

        return new ImportSummary(file.Recipes.Count, updated, unchanged, unknown, skipped, invalid);
    }

    public static void Print(ImportSummary s, bool dryRun, TextWriter w) =>
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"import-servings{(dryRun ? " (dry run: nothing written)" : string.Empty)}: {s.Entries:N0} entries; updated {s.Updated:N0}, unchanged {s.Unchanged:N0}, unknown recipe {s.Unknown:N0}, skipped (admin-edited) {s.SkippedAdmin:N0}, invalid {s.Invalid:N0}."));
}
