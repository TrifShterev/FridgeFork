using System.Collections.Concurrent;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Csv;

internal sealed record PhotoStageResult(int Pending, int Stored, int Failed, int MissingFile);

/// <summary>
/// Gives the loaded <c>epi:</c> recipes without a photo their picture: the JPG is re-encoded by <see cref="IImageProcessor"/>
/// (WebP, longest edge 1200 px, metadata stripped), stored under a new <see cref="MediaKeys.NewRecipeKey"/> in the
/// <see cref="IImageStore"/>, and the recipe gets ImageKey, attribution "Kaggle (CC BY-SA 3.0)" linking the licence, and a Matched search status.
/// Idempotent: recipes that already have an ImageKey are not touched.
/// </summary>
internal static class CsvPhotoStage
{
    public const string Attribution = "Kaggle (CC BY-SA 3.0)";
    public const string AttributionUrl = "https://creativecommons.org/licenses/by-sa/3.0/";
    private static readonly int Parallelism = Math.Max(2, Environment.ProcessorCount);
    private const int ChunkSize = 100;

    public static async Task<PhotoStageResult> RunAsync(
        FridgeForkDbContext db,
        IReadOnlyDictionary<string, CsvRecipeRow> rowsByExternalId,
        IImageProcessor processor,
        IImageStore store,
        TextWriter log,
        CancellationToken cancellationToken)
    {
        var pending = (await db.Recipes
                .AsNoTracking()
                .Where(r => r.Origin == Origin.Catalogue && r.ImageKey == null && r.DeletedAt == null && r.ExternalId != null && r.ExternalId.StartsWith(CsvRecipeRow.ExternalIdPrefix))
                .Select(r => new { r.Id, ExternalId = r.ExternalId! })
                .ToListAsync(cancellationToken))
            .Where(r => rowsByExternalId.ContainsKey(r.ExternalId))
            .OrderBy(r => r.ExternalId, StringComparer.Ordinal)
            .ToList();

        int stored = 0, failed = 0, missing = 0;
        for (var offset = 0; offset < pending.Count; offset += ChunkSize)
        {
            var chunk = pending.Skip(offset).Take(ChunkSize).ToList();
            var results = new ConcurrentDictionary<Guid, string>();
            var failures = 0;
            var missingFiles = 0;

            await Parallel.ForEachAsync(
                chunk,
                new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
                async (item, token) =>
                {
                    var row = rowsByExternalId[item.ExternalId];
                    if (!File.Exists(row.ImagePath))
                    {
                        Interlocked.Increment(ref missingFiles);
                        return;
                    }

                    try
                    {
                        var bytes = await File.ReadAllBytesAsync(row.ImagePath, token);
                        using var stream = new MemoryStream(bytes, writable: false);
                        var processed = await processor.ProcessRecipePhotoAsync(stream, token);
                        if (processed.Content is null)
                        {
                            Interlocked.Increment(ref failures);
                            await log.WriteLineAsync($"  photo {item.ExternalId}: rejected ({processed.Rejection})");
                            return;
                        }

                        var key = MediaKeys.NewRecipeKey(processed.Extension ?? "webp");
                        await store.PutAsync(key, processed.Content, processed.ContentType ?? "image/webp", token);
                        results[item.Id] = key;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Interlocked.Increment(ref failures);
                        await log.WriteLineAsync($"  photo {item.ExternalId}: {ex.Message}");
                    }
                });

            var now = DateTimeOffset.UtcNow;
            foreach (var (id, key) in results)
            {
                var recipeId = id;
                var imageKey = key;
                await db.Recipes
                    .Where(r => r.Id == recipeId && r.ImageKey == null)
                    .ExecuteUpdateAsync(
                        set => set
                            .SetProperty(r => r.ImageKey, imageKey)
                            .SetProperty(r => r.ImageAttribution, Attribution)
                            .SetProperty(r => r.ImageSourceUrl, AttributionUrl)
                            .SetProperty(r => r.ImageSearchStatus, RecipeImageSearchStatus.Matched)
                            .SetProperty(r => r.ImageSearchedAt, now),
                        cancellationToken);
            }

            stored += results.Count;
            failed += failures;
            missing += missingFiles;
            await log.WriteLineAsync($"  photos {Math.Min(offset + ChunkSize, pending.Count),6:N0} / {pending.Count:N0}");
        }

        return new PhotoStageResult(pending.Count, stored, failed, missing);
    }
}
