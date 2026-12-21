using System.Text.Json;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Pipeline;

/// <summary>
/// Database side of export-shop-hints / import-shop-hints (mapping rules live in <see cref="ShopHintTransfer"/>).
/// Import writes no AuditLog rows: the importer has no audit pattern (it has no actor); the file in git is the record.
/// </summary>
internal static class ShopHintTransferRunner
{
    public const int BatchSize = 200;

    private const string NamesUpdatedAction = "products.names-updated";

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "shop-hints.json");

    public static async Task<(ShopHintFile File, int SkippedNoExternalId)> ExportAsync(FridgeForkDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var editedIds = new HashSet<Guid>();
        var targets = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == NamesUpdatedAction && a.TargetId != null)
            .Select(a => a.TargetId!).Distinct().ToListAsync(ct);
        foreach (var t in targets)
        {
            if (Guid.TryParse(t, out var id))
            {
                editedIds.Add(id);
            }
        }

        var rows = await db.Products.AsNoTracking()
            .Select(p => new
            {
                p.Id,
                p.ExternalId,
                p.TypicalPack,
                p.TypicalPackStatus,
                Translations = p.Translations.Select(t => new ShopHintSourceTranslation(t.Lang, t.Name, t.Status, t.ShopSearchTerm, t.ShopSearchTermStatus, t.Synonyms)).ToList(),
            })
            .ToListAsync(ct);

        var skipped = rows.Count(r => string.IsNullOrWhiteSpace(r.ExternalId));
        var source = rows.Where(r => !string.IsNullOrWhiteSpace(r.ExternalId))
            .Select(r => new ShopHintSourceProduct(r.ExternalId!, editedIds.Contains(r.Id), r.TypicalPack, r.TypicalPackStatus, r.Translations));
        return (ShopHintTransfer.Build(source, nowUtc), skipped);
    }

    public static async Task<ShopHintImportSummary> ImportAsync(FridgeForkDbContext db, ShopHintFile file, bool dryRun, DateTime nowUtc, CancellationToken ct)
    {
        var summary = new ShopHintImportSummary();
        var entries = file.Products.Where(p => !string.IsNullOrWhiteSpace(p.ExternalId)).ToList();
        foreach (var batch in entries.Chunk(BatchSize))
        {
            var ids = batch.Select(b => b.ExternalId).ToList();
            var products = await db.Products.Include(p => p.Translations)
                .Where(p => p.ExternalId != null && ids.Contains(p.ExternalId))
                .ToListAsync(ct);
            var byId = products.ToDictionary(p => p.ExternalId!, StringComparer.Ordinal);

            foreach (var entry in batch)
            {
                if (!byId.TryGetValue(entry.ExternalId, out var product))
                {
                    summary.Unknown++;
                    summary.UnknownIds.Add(entry.ExternalId);
                    continue;
                }

                summary.Matched++;
                var result = ShopHintTransfer.Apply(product, entry, nowUtc);
                summary.NamesChanged += result.Names;
                summary.TermsSet += result.Terms;
                summary.PacksSet += result.Packs;
                summary.SynonymsChanged += result.Synonyms;
                if (!result.Changed)
                {
                    summary.Unchanged++;
                }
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

    public static async Task WriteFileAsync(string path, ShopHintFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllBytesAsync(path, ShopHintTransfer.Serialize(file), ct);
    }

    public static async Task<ShopHintFile> ReadFileAsync(string path, CancellationToken ct) =>
        ShopHintTransfer.Deserialize(await File.ReadAllBytesAsync(path, ct));
}
