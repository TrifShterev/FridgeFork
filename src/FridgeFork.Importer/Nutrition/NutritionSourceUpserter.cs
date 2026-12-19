using System.Globalization;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>Counts of one upsert run.</summary>
internal sealed record UpsertCounts(int Inserted, int Updated, int Unchanged, int Retired, int Names, int Portions);

/// <summary>
/// Writes parsed reference foods into <c>NutritionSources</c> / <c>FoodNutrition</c> / <c>FoodNutritionNames</c> /
/// <c>FoodPortions</c>, idempotent by (source, SourceFoodId). Values are rounded to the column scale first, so a re-run is a no-op.
/// </summary>
internal static class NutritionSourceUpserter
{
    private const int SaveEvery = 500;

    public static async Task<UpsertCounts> UpsertAsync(
        FridgeForkDbContext db, NutritionSourceInfo info, IReadOnlyList<ParsedFood> foods, DateTime now, bool dryRun, CancellationToken ct)
    {
        var source = await db.NutritionSources.FirstOrDefaultAsync(s => s.Code == info.Code, ct);
        if (source is null)
        {
            source = new NutritionSource { Code = info.Code, Name = info.Name, AttributionText = info.AttributionText };
            db.NutritionSources.Add(source);
        }

        source.Name = info.Name;
        source.Licence = info.Licence;
        source.AttributionText = info.AttributionText;
        source.Url = info.Url;
        source.ReleaseLabel = info.ReleaseLabel;
        source.ImportedAt = now;
        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
        }

        var existing = source.Id == 0
            ? new Dictionary<string, FoodNutrition>(StringComparer.Ordinal)
            : await db.FoodNutrition
                .Include(f => f.Names)
                .Include(f => f.Portions)
                .Where(f => f.SourceId == source.Id)
                .ToDictionaryAsync(f => f.SourceFoodId, StringComparer.Ordinal, ct);

        int inserted = 0, updated = 0, unchanged = 0, retired = 0, names = 0, portions = 0, pending = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var parsed in foods)
        {
            seen.Add(parsed.SourceFoodId);
            var changed = false;
            if (!existing.TryGetValue(parsed.SourceFoodId, out var food))
            {
                food = new FoodNutrition { SourceFoodId = parsed.SourceFoodId, Source = source, ImportedAt = now, UpdatedAt = now };
                db.FoodNutrition.Add(food);
                existing[parsed.SourceFoodId] = food;
                inserted++;
                changed = true;
            }

            var values = ApplyValues(food, parsed);
            var childChange = SyncNames(food, parsed) | SyncPortions(food, parsed);
            names += parsed.Names.Count;
            portions += parsed.Portions.Count;

            if (food.IsRetired)
            {
                food.IsRetired = false;
                values = true;
            }

            if (!changed && (values || childChange))
            {
                updated++;
                food.UpdatedAt = now;
            }
            else if (!changed)
            {
                unchanged++;
            }

            if (!dryRun && ++pending >= SaveEvery)
            {
                await db.SaveChangesAsync(ct);
                pending = 0;
            }
        }

        foreach (var food in existing.Values.Where(f => !seen.Contains(f.SourceFoodId) && !f.IsRetired))
        {
            food.IsRetired = true;
            food.UpdatedAt = now;
            retired++;
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
        }

        return new UpsertCounts(inserted, updated, unchanged, retired, names, portions);
    }

    private static decimal? R(decimal? value) => value is null ? null : Math.Round(value.Value, 3, MidpointRounding.AwayFromZero);

    private static bool Set<T>(T current, T value, Action<T> assign)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        assign(value);
        return true;
    }

    private static bool ApplyValues(FoodNutrition food, ParsedFood p)
    {
        var changed = false;
        changed |= Set(food.State, p.State, v => food.State = v);
        changed |= Set(food.IsDish, p.IsDish, v => food.IsDish = v);
        changed |= Set(food.EdiblePercent, R(p.EdiblePercent), v => food.EdiblePercent = v);
        changed |= Set(food.EnergyKcal, R(p.EnergyKcal), v => food.EnergyKcal = v);
        changed |= Set(food.SourceEnergyKcal, R(p.SourceEnergyKcal), v => food.SourceEnergyKcal = v);
        changed |= Set(food.ProteinG, R(p.ProteinG), v => food.ProteinG = v);
        changed |= Set(food.CarbohydrateG, R(p.CarbohydrateG), v => food.CarbohydrateG = v);
        changed |= Set(food.FatG, R(p.FatG), v => food.FatG = v);
        changed |= Set(food.FibreG, R(p.FibreG), v => food.FibreG = v);
        changed |= Set(food.SugarsG, R(p.SugarsG), v => food.SugarsG = v);
        changed |= Set(food.AlcoholG, R(p.AlcoholG), v => food.AlcoholG = v);
        changed |= Set(food.SaltG, R(p.SaltG), v => food.SaltG = v);
        changed |= Set(food.IsEnergyFlagged, p.IsEnergyFlagged, v => food.IsEnergyFlagged = v);
        return changed;
    }

    private static bool SyncNames(FoodNutrition food, ParsedFood p)
    {
        var wanted = p.Names.Select(n => (n.Lang, Name: Truncate(n.Name, 200))).Distinct().ToList();
        var changed = false;
        foreach (var name in food.Names.Where(n => !wanted.Contains((n.Lang, n.Name))).ToList())
        {
            food.Names.Remove(name);
            changed = true;
        }

        foreach (var (lang, name) in wanted)
        {
            if (!food.Names.Any(n => n.Lang == lang && n.Name == name))
            {
                food.Names.Add(new FoodNutritionName { Lang = lang, Name = name });
                changed = true;
            }
        }

        return changed;
    }

    private static bool SyncPortions(FoodNutrition food, ParsedFood p)
    {
        var wanted = p.Portions.GroupBy(x => x.Description, StringComparer.Ordinal).Select(g => g.First()).ToList();
        var changed = false;
        foreach (var portion in food.Portions.Where(x => wanted.All(w => w.Description != x.Description)).ToList())
        {
            food.Portions.Remove(portion);
            changed = true;
        }

        foreach (var w in wanted)
        {
            var portion = food.Portions.FirstOrDefault(x => x.Description == w.Description);
            if (portion is null)
            {
                food.Portions.Add(new FoodPortion { Description = w.Description, Unit = w.Unit, Amount = R(w.Amount)!.Value, GramWeight = R(w.GramWeight)!.Value, MillilitreVolume = R(w.MillilitreVolume) });
                changed = true;
                continue;
            }

            changed |= Set(portion.Unit, w.Unit, v => portion.Unit = v);
            changed |= Set(portion.Amount, R(w.Amount)!.Value, v => portion.Amount = v);
            changed |= Set(portion.GramWeight, R(w.GramWeight)!.Value, v => portion.GramWeight = v);
            changed |= Set(portion.MillilitreVolume, R(w.MillilitreVolume), v => portion.MillilitreVolume = v);
        }

        return changed;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    public static string Describe(UpsertCounts c, bool dryRun) => string.Create(CultureInfo.InvariantCulture,
        $"{(dryRun ? "Would insert" : "Inserted")} {c.Inserted:N0}, {(dryRun ? "would update" : "updated")} {c.Updated:N0}, unchanged {c.Unchanged:N0}, retired {c.Retired:N0}; {c.Names:N0} names and {c.Portions:N0} portions in the source.");
}
