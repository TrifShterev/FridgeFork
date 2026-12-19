using System.Globalization;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Retailers;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

internal sealed class UnitWeightSummary
{
    public int Products;
    public int DensityFromPortion;
    public int DensityDefault;
    public int DensityKept;
    public int UnitWeightsPortion;
    public int UnitWeightsPack;
    public int UnitWeightsKept;
    public int VolumeWithoutDensity;
    public int CountablePairsWithoutWeight;
    public List<string> Examples { get; } = [];
}

/// <summary>
/// derive-unit-weights (plan M4): densities and countable unit weights from the matched food's portions, container weights from a
/// Reviewed TypicalPack. Writes Suggested/Portion/TypicalPack values; never overwrites Admin or Confirmed values. The water-like
/// default density (1 g/ml, source Default) is stored explicitly, and only for products whose name is water, broth, stock, vinegar,
/// juice or milk (the plan's list; the calculator has no built-in fallback).
/// </summary>
internal static class UnitWeightStage
{
    private static readonly Unit[] PortionUnits = [Unit.Piece, Unit.Tablespoon, Unit.Teaspoon];

    private static readonly Unit[] ContainerUnits = [Unit.Packet, Unit.Can, Unit.Jar, Unit.Bottle];

    private static readonly Unit[] VolumeUnits = [Unit.Millilitre, Unit.Litre, Unit.Teaspoon, Unit.Tablespoon, Unit.CoffeeSpoon, Unit.TeaCup, Unit.CoffeeCup, Unit.Glass, Unit.Drop];

    // The last word of a product name that makes it a thin, water-like liquid. English and Bulgarian (stemmed like the index).
    private static readonly HashSet<string> WaterLike = new(StringComparer.Ordinal)
    {
        "water", "broth", "stock", "vinegar", "juice", "milk", "вода", "бульон", "оцет", "сок", "мляк", "мляко", "вода", "vesi", "liemi", "etikka", "mehu", "maito",
    };

    // Modifiers that make a "milk" or "juice" thick, dried or concentrated: no default density for them.
    private static readonly HashSet<string> NotThin = new(StringComparer.Ordinal)
    {
        "condensed", "powder", "powdered", "evaporated", "concentrate", "dried", "sweetened", "cream", "dry", "paste", "syrup", "chocolate", "кондензиран", "прахообразен", "концентрат",
    };

    public static async Task<UnitWeightSummary> RunAsync(FridgeForkDbContext db, int top, bool dryRun, CancellationToken ct)
    {
        var summary = new UnitWeightSummary();
        var usage = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var usedUnits = (await db.RecipeIngredients.AsNoTracking().Select(i => new { i.ProductId, i.Quantity.Unit }).Distinct().ToListAsync(ct))
            .GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.Select(x => x.Unit).ToHashSet());
        var products = await db.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatus.Active)
            .Select(p => new
            {
                p.Id,
                p.TypicalPack,
                p.TypicalPackStatus,
                Names = p.Translations.Where(t => t.Name != "").Select(t => new { t.Lang, t.Name }).ToList(),
            })
            .ToListAsync(ct);
        var selected = products.OrderByDescending(p => usage.GetValueOrDefault(p.Id)).ThenBy(p => p.Id).Take(top).ToList();
        var ids = selected.Select(p => p.Id).ToList();

        var profiles = await db.ProductNutritionProfiles.ToDictionaryAsync(p => p.ProductId, ct);
        var weights = (await db.ProductUnitWeights.ToListAsync(ct)).ToDictionary(w => (w.ProductId, w.Unit));
        var foodIds = profiles.Values.Where(p => p.FoodNutritionId != null && p.MatchStatus is NutritionMatchStatus.Suggested or NutritionMatchStatus.Confirmed)
            .Select(p => p.FoodNutritionId!.Value).Distinct().ToList();
        var portionsByFood = new Dictionary<Guid, List<FoodPortion>>();
        foreach (var chunk in foodIds.Chunk(1000))
        {
            foreach (var p in await db.FoodPortions.AsNoTracking().Where(x => chunk.Contains(x.FoodNutritionId)).ToListAsync(ct))
            {
                if (!portionsByFood.TryGetValue(p.FoodNutritionId, out var list))
                {
                    portionsByFood[p.FoodNutritionId] = list = [];
                }

                list.Add(p);
            }
        }

        var now = DateTime.UtcNow;
        foreach (var p in selected)
        {
            summary.Products++;
            profiles.TryGetValue(p.Id, out var profile);
            var hasFood = profile is { FoodNutritionId: not null } && profile.MatchStatus is NutritionMatchStatus.Suggested or NutritionMatchStatus.Confirmed;
            var portions = hasFood && portionsByFood.TryGetValue(profile!.FoodNutritionId!.Value, out var list) ? list : [];

            // ---- density
            var density = Density(portions);
            var enName = p.Names.FirstOrDefault(n => n.Lang == Language.En)?.Name;
            var bgName = p.Names.FirstOrDefault(n => n.Lang == Language.Bg)?.Name;
            // The English name decides when there is one (a Bulgarian "...мляко" is also yoghurt and condensed milk).
            var waterLike = enName is not null ? IsWaterLike(enName, Language.En) : IsWaterLike(bgName, Language.Bg);
            var currentDensity = profile?.DensityGPerMl;
            if (profile is { DensitySource: DensitySource.Admin })
            {
                summary.DensityKept++;
            }
            else if (density is { } d)
            {
                if (!dryRun)
                {
                    profile = Ensure(db, profiles, p.Id, now);
                    profile.DensityGPerMl = d;
                    profile.DensitySource = DensitySource.Portion;
                    profile.UpdatedAt = now;
                }

                currentDensity = d;
                summary.DensityFromPortion++;
            }
            else if (waterLike && currentDensity is null)
            {
                if (!dryRun)
                {
                    profile = Ensure(db, profiles, p.Id, now);
                    profile.DensityGPerMl = 1.0m;
                    profile.DensitySource = DensitySource.Default;
                    profile.UpdatedAt = now;
                }

                currentDensity = 1.0m;
                summary.DensityDefault++;
            }

            var used = usedUnits.GetValueOrDefault(p.Id) ?? [];
            if (currentDensity is null && used.Any(u => VolumeUnits.Contains(u)))
            {
                summary.VolumeWithoutDensity++;
            }

            // ---- countable weights from portions
            foreach (var unit in PortionUnits)
            {
                var picked = PickPortion(portions, unit);
                if (picked is null)
                {
                    if (unit == Unit.Piece && used.Contains(unit) && !weights.ContainsKey((p.Id, unit)))
                    {
                        summary.CountablePairsWithoutWeight++;
                    }

                    continue;
                }

                weights.TryGetValue((p.Id, unit), out var current);
                if (current is not null && (current.Status == UnitWeightStatus.Confirmed || current.Source == UnitWeightSource.Admin))
                {
                    summary.UnitWeightsKept++;
                    continue;
                }

                var grams = Math.Round(picked.GramWeight / Math.Max(picked.Amount, 0.0001m), 2);
                if (grams <= 0)
                {
                    continue;
                }

                if (!dryRun)
                {
                    Upsert(db, profiles, weights, p.Id, unit, grams, UnitWeightSource.Portion, picked.Id, now);
                }

                summary.UnitWeightsPortion++;
            }

            // ---- container weights from a Reviewed TypicalPack
            if (p.TypicalPack is { Amount: > 0 } pack && p.TypicalPackStatus == ShopHintStatus.Reviewed)
            {
                var packGrams = pack.Unit switch
                {
                    Unit.Gram => pack.Amount,
                    Unit.Kilogram => pack.Amount * 1000m,
                    Unit.Millilitre when currentDensity is not null => pack.Amount * currentDensity,
                    Unit.Litre when currentDensity is not null => pack.Amount * 1000m * currentDensity,
                    _ => null,
                };
                if (packGrams is { } g)
                {
                    foreach (var unit in ContainerUnits.Where(used.Contains))
                    {
                        weights.TryGetValue((p.Id, unit), out var current);
                        if (current is not null && (current.Status == UnitWeightStatus.Confirmed || current.Source == UnitWeightSource.Admin))
                        {
                            summary.UnitWeightsKept++;
                            continue;
                        }

                        if (!dryRun)
                        {
                            Upsert(db, profiles, weights, p.Id, unit, Math.Round(g, 2), UnitWeightSource.TypicalPack, null, now);
                        }

                        summary.UnitWeightsPack++;
                    }
                }
            }

            if (summary.Examples.Count < 6 && density is { } dd && enName is not null)
            {
                summary.Examples.Add(string.Create(CultureInfo.InvariantCulture, $"{enName}: {dd:0.###} g/ml"));
            }
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
        }

        return summary;
    }

    private static ProductNutritionProfile Ensure(FridgeForkDbContext db, Dictionary<Guid, ProductNutritionProfile> profiles, Guid productId, DateTime now)
    {
        if (!profiles.TryGetValue(productId, out var row))
        {
            row = new ProductNutritionProfile { ProductId = productId, UpdatedAt = now };
            db.ProductNutritionProfiles.Add(row);
            profiles[productId] = row;
        }

        return row;
    }

    /// <summary>
    /// Writes one suggested weight. When the weight row is new or changes, the product's profile row is touched too (created when missing,
    /// <c>UpdatedAt</c> forced), so its RowVersion is also the concurrency token of the importer's weight writes.
    /// </summary>
    private static void Upsert(
        FridgeForkDbContext db,
        Dictionary<Guid, ProductNutritionProfile> profiles,
        Dictionary<(Guid, Unit), ProductUnitWeight> weights,
        Guid productId,
        Unit unit,
        decimal grams,
        UnitWeightSource source,
        Guid? portionId,
        DateTime now)
    {
        var changed = false;
        if (!weights.TryGetValue((productId, unit), out var row))
        {
            row = new ProductUnitWeight { ProductId = productId, Unit = unit };
            db.ProductUnitWeights.Add(row);
            weights[(productId, unit)] = row;
            changed = true;
        }
        else
        {
            changed = row.GramsPerUnit != grams || row.Source != source || row.FoodPortionId != portionId || row.Status != UnitWeightStatus.Suggested;
        }

        row.GramsPerUnit = grams;
        row.Source = source;
        row.FoodPortionId = portionId;
        row.Status = UnitWeightStatus.Suggested;

        if (changed)
        {
            var profile = Ensure(db, profiles, productId, now);
            profile.UpdatedAt = now;
            if (db.Entry(profile).State == EntityState.Unchanged)
            {
                db.Entry(profile).Property(p => p.UpdatedAt).IsModified = true;
            }
        }
    }

    /// <summary>Median density of the volume portions, preferring real volumes (cup, dl) over spoons (heaped, so less reliable). Null when none is plausible.</summary>
    internal static decimal? Density(IReadOnlyList<FoodPortion> portions)
    {
        static List<decimal> Densities(IEnumerable<FoodPortion> source) =>
            source.Where(p => p.MillilitreVolume is > 0 && p.GramWeight > 0)
                .Select(p => p.GramWeight / p.MillilitreVolume!.Value)
                .Where(d => d is >= 0.1m and <= 3m)
                .OrderBy(d => d)
                .ToList();

        var volumes = Densities(portions.Where(p => p.Unit == Unit.Millilitre));
        if (volumes.Count == 0)
        {
            volumes = Densities(portions);
        }

        return volumes.Count == 0 ? null : Math.Round(volumes[volumes.Count / 2], 3);
    }

    /// <summary>The "medium" portion when the source says so (Fineli KPL_M, USDA "medium"), else the middle one by weight.</summary>
    internal static FoodPortion? PickPortion(IReadOnlyList<FoodPortion> portions, Unit unit)
    {
        var candidates = portions.Where(p => p.Unit == unit && p.GramWeight > 0 && p.Amount > 0).OrderBy(p => p.GramWeight / p.Amount).ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var medium = candidates.FirstOrDefault(p => p.Description.Contains("KPL_M", StringComparison.Ordinal) || p.Description.Contains("medium", StringComparison.OrdinalIgnoreCase));
        return medium ?? candidates[candidates.Count / 2];
    }

    private static bool IsWaterLike(string? name, Language lang)
    {
        var tokens = NutritionFoodIndex.Tokens(lang, name ?? string.Empty);
        return tokens.Length > 0 && WaterLike.Contains(tokens[^1]) && !tokens.Any(t => NotThin.Contains(t));
    }

    public static void Print(UnitWeightSummary s, bool dryRun, TextWriter w)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"derive-unit-weights{(dryRun ? " (dry run, nothing written)" : string.Empty)}: {s.Products:N0} products. Density: {s.DensityFromPortion:N0} from portions, {s.DensityDefault:N0} water-like default (1 g/ml, source Default), {s.DensityKept:N0} Admin kept. "
            + $"Unit weights: {s.UnitWeightsPortion:N0} from portions, {s.UnitWeightsPack:N0} from a Reviewed TypicalPack, {s.UnitWeightsKept:N0} Confirmed/Admin kept."));
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  gaps: products used in a volume unit without density {s.VolumeWithoutDensity:N0}; products used per piece without a piece weight {s.CountablePairsWithoutWeight:N0}."));
        foreach (var e in s.Examples)
        {
            w.WriteLine("  e.g. " + e);
        }
    }
}
