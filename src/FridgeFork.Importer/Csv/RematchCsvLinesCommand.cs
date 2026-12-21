using System.Globalization;
using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Csv;

/// <summary>
/// The <c>rematch-csv-lines</c> verb. Kaggle (<c>epi:*</c>) ingredient lines were attached to a catalogue product by the
/// English source name at import time. When a product's EN name is corrected later, the loaded lines keep pointing at the
/// old product. This re-resolves each line with the same rules as import-csv (<see cref="ProductMatcher"/>, then the
/// <c>en:&lt;name&gt;</c> product the loader creates) and moves only the stale ones: lines whose current product no longer
/// carries the source name as its EN name or synonym. Position <c>n</c> is the n-th kept row (<see cref="CsvRecipeText.KeptRows"/>),
/// exactly as <see cref="CsvLoadPlanner"/> numbers them. Dry run unless <c>apply</c> is set. No AI.
/// </summary>
internal static class RematchCsvLinesCommand
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record ProductInfo(Guid Id, string? ExternalId, string EnName, HashSet<string> Keys);

    private sealed record Line(string RecipeExternalId, int Position, string Source, string Action, ProductInfo? Old, ProductInfo? New, string? Former = null);

    public static async Task<int> RunAsync(FridgeForkDbContext db, string csvStagingDirectory, string reportDirectory, bool apply, IReadOnlySet<string> only, TextWriter w, CancellationToken ct)
    {
        var structured = new Staging(csvStagingDirectory).StructuredRecipes.LoadAll();
        if (structured.Count == 0)
        {
            await Console.Error.WriteLineAsync($"No staged structured recipes in {csvStagingDirectory}.");
            return 2;
        }

        var raw = await db.Products.AsNoTracking()
            .Select(p => new
            {
                p.Id,
                p.ExternalId,
                En = p.Translations.Where(t => t.Lang == Language.En).Select(t => new { t.Name, t.Synonyms }).FirstOrDefault(),
            })
            .ToListAsync(ct);

        var products = new Dictionary<Guid, ProductInfo>();
        var byExternalId = new Dictionary<string, ProductInfo>(StringComparer.Ordinal);
        foreach (var p in raw)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (p.En is not null)
            {
                foreach (var n in p.En.Synonyms.Prepend(p.En.Name))
                {
                    var k = ProductMatcher.Normalise(n);
                    if (k.Length > 0)
                    {
                        keys.Add(k);
                        keys.Add(ProductMatcher.Singular(k));
                    }
                }
            }

            var info = new ProductInfo(p.Id, p.ExternalId, p.En?.Name ?? "(no EN name)", keys);
            products[p.Id] = info;
            if (p.ExternalId is not null)
            {
                byExternalId[p.ExternalId] = info;
            }
        }

        // Rename evidence: former EN names from admin edits (products.names-updated, DetailsJson $.en.old).
        var former = new Dictionary<Guid, HashSet<string>>();
        var formerLabel = new Dictionary<Guid, string>();
        var audits = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "products.names-updated" && a.TargetId != null && a.DetailsJson != null)
            .Select(a => new { a.TargetId, a.DetailsJson })
            .ToListAsync(ct);
        foreach (var a in audits)
        {
            if (!Guid.TryParse(a.TargetId, out var pid))
            {
                continue;
            }

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(a.DetailsJson!);
                if (doc.RootElement.TryGetProperty("en", out var en) && en.ValueKind == System.Text.Json.JsonValueKind.Object
                    && en.TryGetProperty("old", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var k = ProductMatcher.Normalise(o.GetString());
                    if (k.Length > 0)
                    {
                        if (!former.TryGetValue(pid, out var set))
                        {
                            former[pid] = set = new HashSet<string>(StringComparer.Ordinal);
                        }

                        set.Add(k);
                        set.Add(ProductMatcher.Singular(k));
                        formerLabel[pid] = formerLabel.TryGetValue(pid, out var l0) ? l0 + "|" + k : k;
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        var matcher = await ProductMatcher.LoadAsync(db, ct);
        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => r.ExternalId != null && r.ExternalId.StartsWith("epi:"))
            .Select(r => new { r.Id, r.ExternalId, r.AdminEditedAt })
            .ToListAsync(ct);
        var ingredients = (await db.RecipeIngredients.AsNoTracking()
            .Where(i => db.Recipes.Any(r => r.Id == i.RecipeId && r.ExternalId != null && r.ExternalId.StartsWith("epi:")))
            .Select(i => new { i.Id, i.RecipeId, i.Position, i.ProductId })
            .ToListAsync(ct)).ToLookup(i => i.RecipeId);

        var lines = new List<Line>();
        var moves = new List<(Guid LineId, Guid NewProductId, Guid RecipeId)>();
        var recipesNoStaging = 0;
        var recipesCountMismatch = 0;
        var linesChecked = 0;

        foreach (var recipe in recipes.OrderBy(r => r.ExternalId, StringComparer.Ordinal))
        {
            var dbLines = ingredients[recipe.Id].OrderBy(i => i.Position).ToList();
            if (!structured.TryGetValue(recipe.ExternalId!, out var s))
            {
                recipesNoStaging++;
                lines.AddRange(dbLines.Select(i => new Line(recipe.ExternalId!, i.Position, "", "unmapped", Info(products, i.ProductId), null)));
                continue;
            }

            var kept = CsvRecipeText.KeptRows(s);
            if (kept.Count != dbLines.Count || dbLines.Where((l, idx) => l.Position != idx + 1).Any())
            {
                recipesCountMismatch++;
                lines.AddRange(dbLines.Select(i => new Line(recipe.ExternalId!, i.Position, "", "unmapped", Info(products, i.ProductId), null)));
                continue;
            }

            for (var idx = 0; idx < dbLines.Count; idx++)
            {
                linesChecked++;
                var line = dbLines[idx];
                var name = CsvRecipeText.NormalisedProduct(kept[idx]);
                var old = Info(products, line.ProductId);

                ProductInfo? resolved = null;
                if (matcher.Match(name) is { } id && products.TryGetValue(id, out var matched))
                {
                    resolved = matched;
                }
                else if (byExternalId.TryGetValue("en:" + name, out var created))
                {
                    resolved = created;
                }

                if (resolved is null)
                {
                    lines.Add(new Line(recipe.ExternalId!, line.Position, name, "unresolved", old, null));
                    continue;
                }

                if (resolved.Id == line.ProductId || (old is not null && SourceMatches(old, name)))
                {
                    continue; // current product is right, or still carries the source name
                }

                var formerName = old is not null ? formerLabel.GetValueOrDefault(old.Id) : null;
                var hasEvidence = old is not null && former.TryGetValue(old.Id, out var fk)
                    && (fk.Contains(name) || fk.Contains(ProductMatcher.Singular(name)));
                if (!hasEvidence)
                {
                    lines.Add(new Line(recipe.ExternalId!, line.Position, name, "kept-no-rename-evidence", old, resolved, formerName));
                    continue;
                }

                if (only.Count > 0 && (old?.ExternalId is null || !only.Contains(old.ExternalId)))
                {
                    lines.Add(new Line(recipe.ExternalId!, line.Position, name, "not-selected", old, resolved, formerName));
                    continue;
                }

                if (recipe.AdminEditedAt is not null)
                {
                    lines.Add(new Line(recipe.ExternalId!, line.Position, name, "skipped-admin-edited", old, resolved, formerName));
                    continue;
                }

                lines.Add(new Line(recipe.ExternalId!, line.Position, name, apply ? "moved" : "would-move", old, resolved, formerName));
                moves.Add((line.Id, resolved.Id, recipe.Id));
            }
        }

        if (apply && moves.Count > 0)
        {
            var now = DateTime.UtcNow;
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                foreach (var group in moves.GroupBy(m => m.NewProductId))
                {
                    var productId = group.Key;
                    foreach (var chunk in group.Select(m => m.LineId).Chunk(500))
                    {
                        await db.RecipeIngredients.Where(i => chunk.Contains(i.Id)).ExecuteUpdateAsync(u => u.SetProperty(i => i.ProductId, productId), ct);
                    }
                }

                foreach (var chunk in moves.Select(m => m.RecipeId).Distinct().Chunk(500))
                {
                    await db.Recipes.Where(r => chunk.Contains(r.Id)).ExecuteUpdateAsync(u => u.SetProperty(r => r.UpdatedAt, now), ct);
                }

                await tx.CommitAsync(ct);
            });
        }

        Directory.CreateDirectory(reportDirectory);
        var path = Path.Combine(reportDirectory, "rematch-csv-lines-report.csv");
        await File.WriteAllTextAsync(path, BuildCsv(lines), new UTF8Encoding(true), ct);

        w.WriteLine(string.Create(Inv, $"epi recipes: {recipes.Count:N0}; lines checked: {linesChecked:N0}; recipes without staged structure: {recipesNoStaging:N0}; recipes whose line count differs from the staged rows: {recipesCountMismatch:N0}."));
        foreach (var g in lines.GroupBy(l => l.Action).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            w.WriteLine(string.Create(Inv, $"  {g.Key}: {g.Count():N0}"));
        }

        var groups = lines.Where(l => l.Action is "moved" or "would-move" or "skipped-admin-edited" or "not-selected" or "kept-no-rename-evidence" && l.New is not null)
            .GroupBy(l => (l.Action, Old: l.Old?.ExternalId + " " + (l.Former is null ? "" : "[was " + l.Former + "] ") + l.Old?.EnName, New: l.New!.ExternalId + " " + l.New.EnName))
            .OrderByDescending(g => g.Count());
        w.WriteLine("Old product -> new product:");
        foreach (var g in groups)
        {
            w.WriteLine(string.Create(Inv, $"  {g.Count(),5:N0}  [{g.Key.Action}] {g.Key.Old}  ->  {g.Key.New}"));
        }

        w.WriteLine($"Report: {path}");
        w.WriteLine(apply
            ? $"Moved {moves.Count:N0} lines in {moves.Select(m => m.RecipeId).Distinct().Count():N0} recipes. Now run: dotnet run --project src/FridgeFork.Importer -- calc-nutrition --all"
            : "Dry run: nothing written. Re-run with --apply to move the lines, then run calc-nutrition --all.");
        return 0;
    }

    private static ProductInfo? Info(Dictionary<Guid, ProductInfo> products, Guid id) => products.GetValueOrDefault(id);

    /// <summary>True when the product's EN name or synonyms (or their singular forms) cover the source name or its singular.</summary>
    private static bool SourceMatches(ProductInfo product, string name) =>
        product.Keys.Contains(name) || product.Keys.Contains(ProductMatcher.Singular(name));

    private static string BuildCsv(List<Line> lines)
    {
        var sb = new StringBuilder("RecipeExternalId,Position,SourceName,OldProductExternalId,OldEnName,FormerEnNames,NewProductExternalId,NewEnName,Action\n");
        foreach (var l in lines)
        {
            sb.AppendJoin(',', Esc(l.RecipeExternalId), l.Position.ToString(Inv), Esc(l.Source), Esc(l.Old?.ExternalId), Esc(l.Old?.EnName), Esc(l.Former), Esc(l.New?.ExternalId), Esc(l.New?.EnName), l.Action).Append('\n');
        }

        return sb.ToString();
    }

    private static string Esc(string? v) => v is null ? "" : "\"" + v.Replace("\"", "\"\"") + "\"";
}
