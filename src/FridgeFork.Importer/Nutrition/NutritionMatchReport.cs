using System.Globalization;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>The product-matching half of nutrition-report: profiles by status and method, top-N line coverage, products with no candidate.</summary>
internal static class NutritionMatchReport
{
    public static async Task PrintAsync(FridgeForkDbContext db, TextWriter w, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var profiles = await db.ProductNutritionProfiles.AsNoTracking()
            .Select(p => new { p.ProductId, p.MatchStatus, p.MatchMethod, HasFood = p.FoodNutritionId != null })
            .ToListAsync(ct);
        w.WriteLine("Product profiles by status and method:");
        if (profiles.Count == 0)
        {
            w.WriteLine("  none yet. Run match-nutrition.");
        }

        foreach (var g in profiles.GroupBy(p => (p.MatchStatus, p.MatchMethod)).OrderBy(g => g.Key.MatchStatus).ThenBy(g => g.Key.MatchMethod))
        {
            w.WriteLine(string.Create(inv, $"  {g.Key.MatchStatus,-10} {(g.Key.MatchMethod?.ToString() ?? "-"),-8} {g.Count(),6:N0}"));
        }

        var usage = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var total = usage.Values.Sum(v => (long)v);
        var ordered = usage.OrderByDescending(p => p.Value).ThenBy(p => p.Key).ToList();
        var matched = profiles.Where(p => p.HasFood && p.MatchStatus is NutritionMatchStatus.Suggested or NutritionMatchStatus.Confirmed).Select(p => p.ProductId).ToHashSet();
        var confirmed = profiles.Where(p => p.MatchStatus == NutritionMatchStatus.Confirmed && p.HasFood).Select(p => p.ProductId).ToHashSet();
        w.WriteLine(string.Create(inv, $"Recipe lines: {total:N0} over {ordered.Count:N0} products. Coverage of the top N products by usage (lines in top N / with a food / Confirmed):"));
        foreach (var n in new[] { 100, 500, 1000, 3000 })
        {
            var top = ordered.Take(n).ToList();
            var lines = top.Sum(p => (long)p.Value);
            var withFood = top.Where(p => matched.Contains(p.Key)).Sum(p => (long)p.Value);
            var conf = top.Where(p => confirmed.Contains(p.Key)).Sum(p => (long)p.Value);
            w.WriteLine(string.Create(inv, $"  top {n,5}: {100.0 * lines / Math.Max(1, total),5:0.0} % of all lines; {100.0 * withFood / Math.Max(1, total),5:0.0} % have a Suggested/Confirmed food; {100.0 * conf / Math.Max(1, total),5:0.0} % Confirmed"));
        }

        var open = ordered.Where(p => !matched.Contains(p.Key)).Take(300).ToList();
        if (open.Count == 0)
        {
            return;
        }

        var index = await NutritionFoodIndex.LoadAsync(db, ct);
        var ids = open.Select(o => o.Key).ToList();
        var products = (await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, Translations = p.Translations.Select(t => new { t.Lang, t.Name, t.Synonyms }).ToList() }).ToListAsync(ct)).ToDictionary(p => p.Id);
        var none = new List<string>();
        foreach (var (id, lines) in open)
        {
            if (!products.TryGetValue(id, out var p))
            {
                continue;
            }

            var names = NutritionMatchStage.BuildNames(p.Translations.Select(t => (t.Lang, t.Name, (IReadOnlyList<string>)t.Synonyms)));
            if (index.Search(names, 1).Count == 0)
            {
                none.Add($"{(p.Translations.FirstOrDefault(t => t.Lang == Language.Bg)?.Name ?? p.Translations.FirstOrDefault()?.Name ?? "?")} ({lines})");
            }
        }

        w.WriteLine(string.Create(inv, $"Products with no candidate food among the 300 most used still without a food: {none.Count:N0}. Top: {string.Join("; ", none.Take(15))}"));
    }
}
