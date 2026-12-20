using System.Globalization;
using System.Text.RegularExpressions;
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
    public int DensityFromDonor;
    public int DensityDefault;
    public int DensityKept;
    public int UnitWeightsPortion;
    public int UnitWeightsDonor;
    public int UnitWeightsFallback;
    public int UnitWeightsPack;
    public int UnitWeightsKept;
    public int VolumeWithoutDensity;
    public int CountablePairsWithoutWeight;
    public int ProductsWithDonor;
    public List<string> Examples { get; } = [];

    /// <summary>Weights stored (or, in a dry run, that would be stored), per unit and origin.</summary>
    public Dictionary<(Unit Unit, string Origin), int> ByUnitOrigin { get; } = [];

    /// <summary>Products x unit (or density) still without a weight after the run, with the recipe lines that use it.</summary>
    public List<UnitWeightGap> Gaps { get; } = [];

    public List<UnitWeightRow> Rows { get; } = [];
}

internal sealed record UnitWeightGap(string Product, string Unit, int Lines);

internal sealed record UnitWeightRow(
    string Product, string BgName, int ProductLines, string Unit, decimal? Grams, int UnitLines, string Origin,
    string DonorSource, string DonorFoodId, string DonorName, string Portion);

/// <summary>
/// derive-unit-weights (plan M4): densities and countable unit weights from the matched food's portions, container weights from a
/// Reviewed TypicalPack. Writes Suggested/Portion/TypicalPack values; never overwrites Admin or Confirmed values. The water-like
/// default density (1 g/ml, source Default) is stored explicitly, and only for products whose name is water, broth, stock, vinegar,
/// juice or milk (the plan's list; the calculator has no built-in fallback).
/// <para>
/// Donor portions: when the matched food (often Fineli or НЦОЗА) has no portion for a unit, the portion is borrowed from the closest
/// USDA food for the same product (same deterministic ranking as match-nutrition, English names, USDA sources only: SR first, then
/// Foundation, then FNDDS). Nutrient values always stay with the matched food. A donor weight is Suggested and its
/// <c>FoodPortionId</c> points at the donor portion. <c>noDonor</c> restores the portion-only behaviour.
/// </para>
/// </summary>
internal static class UnitWeightStage
{
    private static readonly Unit[] PortionUnits = [Unit.Piece, Unit.Tablespoon, Unit.Teaspoon];

    // Only derived when the product is used with the unit in recipe lines.
    private static readonly Unit[] ExtraUnits = [Unit.Clove, Unit.Head, Unit.Slice, Unit.Leaf, Unit.Sprig, Unit.Bunch, Unit.Handful];

    private static readonly Unit[] ContainerUnits = [Unit.Packet, Unit.Can, Unit.Jar, Unit.Bottle];

    private static readonly Unit[] VolumeUnits = [Unit.Millilitre, Unit.Litre, Unit.Teaspoon, Unit.Tablespoon, Unit.CoffeeSpoon, Unit.TeaCup, Unit.CoffeeCup, Unit.Glass, Unit.Drop];

    // A donor must score at least MinDonorScore in the shared ranking (all product words in the food name; every extra word costs 6 points)
    // and be within DonorWindow points of the best USDA candidate, and it must pass DonorAllowed (plain, not a processed or composite food).
    private const int MinDonorScore = 55;
    private const int DonorWindow = 12;
    private const int MaxDonors = 6;

    // American spellings for the donor search only (the product names keep theirs).
    private static readonly Dictionary<string, string> UsSpelling = new(StringComparer.Ordinal)
    {
        ["yoghurt"] = "yogurt", ["courgette"] = "zucchini", ["courgettes"] = "zucchini", ["aubergine"] = "eggplant", ["rocket"] = "arugula",
        ["coriander"] = "cilantro", ["icing sugar"] = "powdered sugar", ["caster sugar"] = "sugar", ["spring onion"] = "scallion", ["spring onions"] = "scallion",
    };

    // Words in a donor's name that make it a processed, cooked or composite food, so it is no donor for a plain product unless the product says so too (stemmed like the index).
    private static readonly HashSet<string> ProcessingWords = new(StringComparer.Ordinal)
    {
        "cooked", "boiled", "baked", "roasted", "fried", "canned", "pickled", "dried", "dehydrated", "frozen", "juice", "powder", "sauce", "soup", "oil", "babyfood", "baby",
        "candy", "beverage", "drained", "stewed", "sweetened", "smoked", "cured", "breaded", "sprouted", "prepared", "mix", "dessert", "cookie", "bagel", "bread", "cake",
        "cereal", "pie", "pudding", "drink", "snack", "bar", "fast", "restaurant", "tofu", "soy", "nondairy", "vegetarian", "analog", "substitute", "stuffed", "creamed", "braised", "grilled", "toasted", "freeze-dried", "instant", "imitation",
    };

    // USDA names start with a food group ("Spices, cinnamon, ground"; "Nuts, walnuts, english"); these groups hold the plain ingredient itself.
    private static readonly HashSet<string> PlainGroups = new(StringComparer.Ordinal)
    {
        "spice", "nut", "seed", "sugar", "sweetener", "cheese", "cream", "milk", "fish", "mollusk", "crustacean", "bean", "pea", "lentil", "pepper", "mushroom", "squash",
        "cabbage", "lettuce", "rice", "wheat", "flour", "pasta", "seaweed", "vinegar", "mustard", "salt", "yogurt", "egg", "pork", "beef", "chicken", "lamb", "veal", "turkey",
        "tea", "coffee", "cocoa", "chocolate", "syrup", "honey", "herb", "vegetable", "fruit", "leavening", "agent", "cornstarch", "starch", "oat", "corn", "soybean", "game", "meat",
        "alcoholic", "wine", "beer", "nutmeg", "tomato", "potato", "onion", "garlic", "carrot", "peanut", "almond", "olive", "coconut", "apple", "lemon", "lime", "orange",
    };

    private static readonly string[] DonorSourceOrder = ["usda-sr", "usda-foundation", "usda-fndds"];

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

    private sealed record Donor(IndexedFood Food, List<FoodPortion> Portions);

    public static async Task<UnitWeightSummary> RunAsync(FridgeForkDbContext db, int top, bool dryRun, CancellationToken ct, bool noDonor = false)
    {
        var summary = new UnitWeightSummary();
        var usage = await db.RecipeIngredients.AsNoTracking().GroupBy(i => i.ProductId).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var unitLines = (await db.RecipeIngredients.AsNoTracking().GroupBy(i => new { i.ProductId, i.Quantity.Unit }).Select(g => new { g.Key.ProductId, g.Key.Unit, N = g.Count() }).ToListAsync(ct))
            .GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Unit, x => x.N));
        var products = await db.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatus.Active)
            .Select(p => new
            {
                p.Id,
                p.TypicalPack,
                p.TypicalPackStatus,
                Names = p.Translations.Where(t => t.Name != "").Select(t => new { t.Lang, t.Name, t.Synonyms }).ToList(),
            })
            .ToListAsync(ct);
        var selected = products.OrderByDescending(p => usage.GetValueOrDefault(p.Id)).ThenBy(p => p.Id).Take(top).ToList();

        var profiles = await db.ProductNutritionProfiles.ToDictionaryAsync(p => p.ProductId, ct);
        var weights = (await db.ProductUnitWeights.ToListAsync(ct)).ToDictionary(w => (w.ProductId, w.Unit));
        var have = weights.Keys.ToHashSet();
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

        // ---- the donor index: USDA foods and their portions (loaded once)
        NutritionFoodIndex? index = null;
        var usdaPortions = new Dictionary<Guid, List<FoodPortion>>();
        var foodsById = new Dictionary<Guid, IndexedFood>();
        if (!noDonor)
        {
            index = await NutritionFoodIndex.LoadAsync(db, ct);
            foodsById = index.Foods.ToDictionary(f => f.Id);
            var usdaSourceIds = await db.NutritionSources.AsNoTracking().Where(s => DonorSourceOrder.Contains(s.Code)).Select(s => s.Id).ToListAsync(ct);
            var portionRows = await (from p in db.FoodPortions.AsNoTracking()
                                     join f in db.FoodNutrition.AsNoTracking() on p.FoodNutritionId equals f.Id
                                     where usdaSourceIds.Contains(f.SourceId) && p.Unit != null
                                     select p).ToListAsync(ct);
            foreach (var p in portionRows)
            {
                if (!usdaPortions.TryGetValue(p.FoodNutritionId, out var list))
                {
                    usdaPortions[p.FoodNutritionId] = list = [];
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
            var enName = p.Names.FirstOrDefault(n => n.Lang == Language.En)?.Name;
            var bgName = p.Names.FirstOrDefault(n => n.Lang == Language.Bg)?.Name;
            var display = enName ?? bgName ?? p.Names.FirstOrDefault()?.Name ?? "?";
            var productLines = usage.GetValueOrDefault(p.Id);
            var lines = unitLines.GetValueOrDefault(p.Id) ?? [];
            var used = lines.Keys.ToHashSet();

            // ---- donors (matched food first, then the closest USDA foods)
            var donors = new List<Donor>();
            if (index is not null && enName is not null)
            {
                var names = FoodSearchNames.From(p.Names.Where(n => n.Lang == Language.En).Select(n => (n.Lang, Us(n.Name), (IReadOnlyList<string>)n.Synonyms.Select(Us).ToList())));
                foreach (var food in FindDonors(index, names, ProductTokens(p.Names.Where(n => n.Lang == Language.En).Select(n => n.Name))))
                {
                    if (hasFood && food.Id == profile!.FoodNutritionId)
                    {
                        continue;
                    }

                    if (usdaPortions.TryGetValue(food.Id, out var dp))
                    {
                        donors.Add(new Donor(food, dp));
                    }
                }
            }

            if (donors.Count > 0)
            {
                summary.ProductsWithDonor++;
            }

            // ---- density
            var density = Density(portions);
            // The English name decides when there is one (a Bulgarian "...мляко" is also yoghurt and condensed milk).
            var waterLike = enName is not null ? IsWaterLike(enName, Language.En) : IsWaterLike(bgName, Language.Bg);
            var currentDensity = profile?.DensityGPerMl;
            Donor? densityDonor = null;
            if (density is null && profile is not { DensitySource: DensitySource.Admin })
            {
                foreach (var d in donors)
                {
                    if (Density(d.Portions) is { } dd)
                    {
                        density = dd;
                        densityDonor = d;
                        break;
                    }
                }
            }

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
                if (densityDonor is null)
                {
                    summary.DensityFromPortion++;
                }
                else
                {
                    summary.DensityFromDonor++;
                    summary.Rows.Add(new UnitWeightRow(display, bgName ?? string.Empty, productLines, "Density g/ml", d, 0, "Donor", densityDonor.Food.Source, densityDonor.Food.SourceFoodId, densityDonor.Food.EnName ?? string.Empty, "volume portions (cup, fl oz, tbsp, tsp)"));
                }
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

            if (currentDensity is null)
            {
                var volumeLines = lines.Where(kv => VolumeUnits.Contains(kv.Key)).Sum(kv => kv.Value);
                if (volumeLines > 0)
                {
                    summary.VolumeWithoutDensity++;
                    summary.Gaps.Add(new UnitWeightGap(display, "Density (volume units)", volumeLines));
                }
            }

            // ---- countable weights from portions (the matched food first, then a donor)
            void Store(Unit unit, FoodPortion portion, Donor? donor, string origin, decimal? perUnitOverride = null)
            {
                weights.TryGetValue((p.Id, unit), out var current);
                if (current is not null && (current.Status == UnitWeightStatus.Confirmed || current.Source == UnitWeightSource.Admin))
                {
                    summary.UnitWeightsKept++;
                    return;
                }

                var grams = perUnitOverride ?? Math.Round(portion.GramWeight / Math.Max(portion.Amount, 0.0001m), 2);
                if (grams <= 0)
                {
                    return;
                }

                if (!dryRun)
                {
                    Upsert(db, profiles, weights, p.Id, unit, grams, UnitWeightSource.Portion, portion.Id, now);
                }

                have.Add((p.Id, unit));
                switch (origin)
                {
                    case "MatchedFood":
                        summary.UnitWeightsPortion++;
                        break;
                    case "Donor":
                        summary.UnitWeightsDonor++;
                        break;
                    default:
                        summary.UnitWeightsFallback++;
                        break;
                }

                summary.ByUnitOrigin[(unit, origin)] = summary.ByUnitOrigin.GetValueOrDefault((unit, origin)) + 1;
                summary.Rows.Add(new UnitWeightRow(display, bgName ?? string.Empty, productLines, unit.ToString(), grams, lines.GetValueOrDefault(unit), origin,
                    donor?.Food.Source ?? string.Empty, donor?.Food.SourceFoodId ?? string.Empty, donor?.Food.EnName ?? string.Empty, portion.Description));
            }

            (FoodPortion Portion, Donor? Donor)? Pick(Unit unit, bool allowDonor)
            {
                if (PickPortion(portions, unit) is { } own)
                {
                    return (own, null);
                }

                if (allowDonor)
                {
                    foreach (var d in donors)
                    {
                        if (PickPortion(d.Portions, unit) is { } dp)
                        {
                            return (dp, d);
                        }
                    }
                }

                return null;
            }

            foreach (var unit in noDonor ? PortionUnits : [.. PortionUnits, .. ExtraUnits])
            {
                var isExtra = !PortionUnits.Contains(unit);
                if (isExtra && !used.Contains(unit))
                {
                    continue;
                }

                var picked = Pick(unit, allowDonor: !noDonor && used.Contains(unit));
                if (picked is { } hit)
                {
                    Store(unit, hit.Portion, hit.Donor, hit.Donor is null ? "MatchedFood" : "Donor");
                    continue;
                }

                // A head with no head portion: an onion-like product is one medium piece; a garlic-like one (it has cloves) stays missing.
                if (unit == Unit.Head && !noDonor && Pick(Unit.Clove, allowDonor: true) is null && Pick(Unit.Piece, allowDonor: true) is { } piece)
                {
                    Store(unit, piece.Portion, piece.Donor, "PieceFallback");
                    continue;
                }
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

                        have.Add((p.Id, unit));
                        summary.UnitWeightsPack++;
                    }
                }
            }

            // ---- gaps: what the recipes use that still has no weight
            foreach (var unit in new[] { Unit.Piece }.Concat(ExtraUnits).Concat(ContainerUnits))
            {
                if (used.Contains(unit) && !have.Contains((p.Id, unit)))
                {
                    if (unit == Unit.Piece)
                    {
                        summary.CountablePairsWithoutWeight++;
                    }

                    summary.Gaps.Add(new UnitWeightGap(display, unit.ToString(), lines[unit]));
                    summary.Rows.Add(new UnitWeightRow(display, bgName ?? string.Empty, productLines, unit.ToString(), null, lines[unit], "Missing", string.Empty, string.Empty, string.Empty, string.Empty));
                }
            }

            if (summary.Examples.Count < 6 && density is { } dens && enName is not null && densityDonor is null)
            {
                summary.Examples.Add(string.Create(CultureInfo.InvariantCulture, $"{enName}: {dens:0.###} g/ml"));
            }
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
        }

        return summary;
    }

    /// <summary>The USDA foods that may lend portions to a product: plain foods matching its English name well, SR before Foundation before FNDDS.</summary>
    private static string Us(string name)
    {
        var lower = name.Trim().ToLowerInvariant();
        foreach (var (from, to) in UsSpelling)
        {
            lower = Regex.Replace(lower, @"\b" + Regex.Escape(from) + @"\b", to);
        }

        return lower;
    }

    private static HashSet<string> ProductTokens(IEnumerable<string> enNames) =>
        enNames.SelectMany(n => NutritionFoodIndex.Tokens(Language.En, Us(n))).ToHashSet(StringComparer.Ordinal);

    /// <summary>A donor is a plain food of the same kind: no processed or composite words the product lacks, and its USDA food group is the product or a plain ingredient group.</summary>
    internal static bool DonorAllowed(IndexedFood food, HashSet<string> productTokens)
    {
        if (food.EnName is null || (food.State is FoodState.Cooked or FoodState.Prepared && !productTokens.Overlaps(["cooked", "boiled", "baked", "roasted", "fried", "prepared", "canned"])))
        {
            return false;
        }

        var tokens = NutritionFoodIndex.Tokens(Language.En, food.EnName);
        var group = NutritionFoodIndex.Tokens(Language.En, food.EnName.Split(',')[0]);

        // Spices are always "dried, ground": the processing words do not apply to them.
        if (!group.Contains("spice") && tokens.Any(t => ProcessingWords.Contains(t) && !productTokens.Contains(t)))
        {
            return false;
        }

        return group.Length > 0 && (group.Any(productTokens.Contains) || group.All(PlainGroups.Contains));
    }

    private static List<IndexedFood> FindDonors(NutritionFoodIndex index, FoodSearchNames names, HashSet<string> productTokens)
    {
        var ranked = index.Search(names, 400)
            .Select(c => (Food: index.Foods[c.FoodIndex], Candidate: c))
            .Where(x => Array.IndexOf(DonorSourceOrder, x.Food.Source) >= 0 && !x.Food.IsDish && DonorAllowed(x.Food, productTokens))
            .ToList();
        if (ranked.Count == 0)
        {
            return [];
        }

        var best = ranked.Max(x => x.Candidate.BaseScore);
        if (best < MinDonorScore)
        {
            return [];
        }

        return ranked
            .Where(x => x.Candidate.BaseScore >= Math.Max(MinDonorScore, best - DonorWindow))
            .OrderBy(x => Array.IndexOf(DonorSourceOrder, x.Food.Source))
            .ThenByDescending(x => x.Candidate.Rank)
            .ThenBy(x => x.Food.SourceFoodId, StringComparer.Ordinal)
            .Take(MaxDonors)
            .Select(x => x.Food)
            .ToList();
    }

    public static void WriteReport(UnitWeightSummary s, string path)
    {
        static string Q(string? v) => '"' + (v ?? string.Empty).Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(true));
        w.WriteLine("product_en,product_bg,product_lines,unit,grams,unit_lines,origin,donor_source,donor_food_id,donor_food,portion");
        foreach (var r in s.Rows.OrderByDescending(r => r.ProductLines).ThenBy(r => r.Product, StringComparer.Ordinal).ThenBy(r => r.Unit, StringComparer.Ordinal))
        {
            w.WriteLine(string.Join(',', Q(r.Product), Q(r.BgName), r.ProductLines.ToString(CultureInfo.InvariantCulture), Q(r.Unit),
                r.Grams?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty, r.UnitLines.ToString(CultureInfo.InvariantCulture), Q(r.Origin),
                Q(r.DonorSource), Q(r.DonorFoodId), Q(r.DonorName), Q(r.Portion)));
        }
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
            $"derive-unit-weights{(dryRun ? " (dry run, nothing written)" : string.Empty)}: {s.Products:N0} products ({s.ProductsWithDonor:N0} with a USDA donor). Density: {s.DensityFromPortion:N0} from the matched food, {s.DensityFromDonor:N0} from a donor, {s.DensityDefault:N0} water-like default (1 g/ml, source Default), {s.DensityKept:N0} Admin kept. "
            + $"Unit weights: {s.UnitWeightsPortion:N0} from the matched food, {s.UnitWeightsDonor:N0} from a donor, {s.UnitWeightsFallback:N0} head = piece fallback, {s.UnitWeightsPack:N0} from a Reviewed TypicalPack, {s.UnitWeightsKept:N0} Confirmed/Admin kept."));
        foreach (var g in s.ByUnitOrigin.GroupBy(kv => kv.Key.Unit).OrderBy(g => g.Key))
        {
            w.WriteLine("  " + g.Key + ": " + string.Join(", ", g.OrderBy(kv => kv.Key.Origin, StringComparer.Ordinal).Select(kv => $"{kv.Key.Origin} {kv.Value:N0}")));
        }

        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  gaps: products used in a volume unit without density {s.VolumeWithoutDensity:N0}; products used per piece without a piece weight {s.CountablePairsWithoutWeight:N0}."));
        foreach (var gap in s.Gaps.OrderByDescending(x => x.Lines).Take(30))
        {
            w.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    still missing: {gap.Product} / {gap.Unit}: {gap.Lines:N0} lines"));
        }

        foreach (var e in s.Examples)
        {
            w.WriteLine("  e.g. " + e);
        }
    }
}
