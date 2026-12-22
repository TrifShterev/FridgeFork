using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="IFoodNutritionSearch"/>: name search over <c>FoodNutritionNames</c>, the importer's deterministic candidates of a
/// product (through the cached <see cref="NutritionFoodIndex"/>), one food in full and the source list. Read-only, no tracking.
/// </summary>
public sealed class FoodNutritionSearch(FridgeForkDbContext db, NutritionFoodIndexCache indexCache) : IFoodNutritionSearch
{
    private const string Escape = "\\";

    // Rank * 1000 + name length: names are at most 200 characters, so the key sorts by rank, then length.
    private const int RankStep = 1000;

    public async Task<FoodSearchPage> SearchAsync(FoodSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var term = query.Search.Trim();
        var escaped = NutritionFoodRows.EscapeLike(term);
        var contains = "%" + escaped + "%";
        var prefix = escaped + "%";
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);

        var names = db.FoodNutritionNames.AsNoTracking().Where(n => EF.Functions.Like(n.Name, contains, Escape));
        if (query.Lang is { } lang)
        {
            names = names.Where(n => n.Lang == lang);
        }

        var foods = db.FoodNutrition.AsNoTracking().AsQueryable();
        if (!query.IncludeUnusable)
        {
            foods = foods.Where(f => !f.IsRetired && !f.IsEnergyFlagged && f.EnergyKcal != null);
        }

        if (query.SourceCode is { } code)
        {
            foods = foods.Where(f => f.Source!.Code == code);
        }

        // One row per (food, matching name) with its sort key; then the best key per food.
        var hits = from n in names
                   join f in foods on n.FoodNutritionId equals f.Id
                   select new
                   {
                       FoodId = f.Id,
                       SourceCode = f.Source!.Code,
                       f.SourceFoodId,
                       Key = ((n.Name == term ? 0 : EF.Functions.Like(n.Name, prefix, Escape) ? 1 : 2) * RankStep) + n.Name.Length,
                   };
        var best = hits
            .GroupBy(h => new { h.FoodId, h.SourceCode, h.SourceFoodId })
            .Select(g => new { g.Key.FoodId, g.Key.SourceCode, g.Key.SourceFoodId, Best = g.Min(h => h.Key) });

        var total = await best.CountAsync(cancellationToken);
        var pageRows = await best
            .OrderBy(b => b.Best).ThenBy(b => b.SourceCode).ThenBy(b => b.SourceFoodId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        if (pageRows.Count == 0)
        {
            return new FoodSearchPage([], total);
        }

        // The matching name of each food on the page (same rank and length rules, ties by name then language).
        var ids = pageRows.Select(r => r.FoodId).ToList();
        var matched = (await names
            .Where(n => ids.Contains(n.FoodNutritionId))
            .Select(n => new
            {
                n.FoodNutritionId,
                n.Lang,
                n.Name,
                Key = ((n.Name == term ? 0 : EF.Functions.Like(n.Name, prefix, Escape) ? 1 : 2) * RankStep) + n.Name.Length,
            })
            .ToListAsync(cancellationToken))
            .GroupBy(n => n.FoodNutritionId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(n => n.Key).ThenBy(n => n.Name, StringComparer.Ordinal).ThenBy(n => n.Lang).First());

        var summaries = await NutritionFoodRows.LoadAsync(db, ids, cancellationToken);
        var items = new List<FoodSearchHit>(pageRows.Count);
        foreach (var row in pageRows)
        {
            if (summaries.TryGetValue(row.FoodId, out var food) && matched.TryGetValue(row.FoodId, out var name))
            {
                items.Add(new FoodSearchHit(food.Summary, name.Name, name.Lang));
            }
        }

        return new FoodSearchPage(items, total);
    }

    public async Task<IReadOnlyList<FoodCandidateRecord>> CandidatesForProductAsync(Guid productId, int max, CancellationToken cancellationToken)
    {
        max = Math.Clamp(max, 1, 20);
        var translations = await db.ProductTranslations.AsNoTracking()
            .Where(t => t.ProductId == productId)
            .Select(t => new { t.Lang, t.Name, t.Synonyms })
            .ToListAsync(cancellationToken);
        if (translations.Count == 0)
        {
            return [];
        }

        var names = FoodSearchNames.From(translations.Select(t => (t.Lang, t.Name, (IReadOnlyList<string>)t.Synonyms)));
        var index = await indexCache.GetAsync(cancellationToken);
        var ranked = index.Search(names, max);
        if (ranked.Count == 0)
        {
            return [];
        }

        var summaries = await NutritionFoodRows.LoadAsync(db, [.. ranked.Select(c => index.Foods[c.FoodIndex].Id)], cancellationToken);
        var result = new List<FoodCandidateRecord>(ranked.Count);
        foreach (var candidate in ranked)
        {
            // A food deleted since the index was built is simply left out.
            if (summaries.TryGetValue(index.Foods[candidate.FoodIndex].Id, out var food))
            {
                result.Add(new FoodCandidateRecord(food.Summary, candidate.BaseScore, (FoodCandidateTier)(int)candidate.Tier));
            }
        }

        return result;
    }

    public Task<FoodDetailRecord?> GetFoodAsync(Guid foodId, CancellationToken cancellationToken) =>
        NutritionFoodRows.DetailAsync(db, foodId, cancellationToken);

    public async Task<IReadOnlyList<NutritionSourceRecord>> ListSourcesAsync(CancellationToken cancellationToken)
    {
        var rows = await db.NutritionSources.AsNoTracking()
            .OrderBy(s => s.Code)
            .Select(s => new
            {
                s.Code,
                s.Name,
                s.Licence,
                s.AttributionText,
                s.Url,
                s.ReleaseLabel,
                FoodCount = db.FoodNutrition.Count(f => f.SourceId == s.Id),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(s => new NutritionSourceRecord(s.Code, s.Name, s.Licence, s.AttributionText, s.Url, s.ReleaseLabel, s.FoodCount))];
    }
}
