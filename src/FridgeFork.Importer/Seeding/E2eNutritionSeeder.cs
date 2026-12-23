using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Seeding;

/// <summary>
/// A minimal nutrition seed for the e2e profile (nutrition plan section 7.3): a few reference foods with portions, and Confirmed
/// profiles and unit weights for the seeded products they belong to. The values are round test numbers, not real analyses.
/// <c>RecipeNutrition</c> stays empty: the calculator fills it later. Idempotent; re-running (or --reset) restores the seed values.
/// </summary>
internal static class E2eNutritionSeeder
{
    private const string SourceCode = "admin";
    private const string Citation = "E2E seed data: round test values, not a real analysis.";

    private sealed record SeedFood(
        string Key, string En, string Bg, string Fi,
        decimal Protein, decimal Carbs, decimal Fat, decimal Fibre, decimal Sugars, decimal Salt,
        decimal? GramsPerDl, bool Negligible, params (Unit Unit, decimal Grams)[] Pieces);

    private static readonly SeedFood[] Foods =
    [
        new("flour", "WHEAT FLOUR", "Брашно", "VEHNÄJAUHO", 10m, 72m, 1m, 3m, 1m, 0m, 55m, false),
        new("sugar", "SUGAR", "Захар", "SOKERI", 0m, 100m, 0m, 0m, 100m, 0m, 85m, false),
        new("sunflower-oil", "SUNFLOWER OIL", "Слънчогледово олио", "AURINGONKUKKAÖLJY", 0m, 0m, 100m, 0m, 0m, 0m, 92m, false),
        new("milk", "MILK, WHOLE", "Мляко", "MAITO, TÄYS", 3.4m, 4.7m, 3.5m, 0m, 4.7m, 0.1m, 103m, false),
        new("butter", "BUTTER", "Масло", "VOI", 0.6m, 0.5m, 82m, 0m, 0.5m, 0.1m, 92m, false),
        new("egg", "EGG, HEN, WHOLE", "Яйца", "KANANMUNA", 12.5m, 0.5m, 10m, 0m, 0.5m, 0.3m, null, false, (Unit.Piece, 55m)),
        new("tomato", "TOMATO", "Домати", "TOMAATTI", 0.9m, 2.8m, 0.2m, 1.2m, 2.8m, 0m, null, false, (Unit.Piece, 100m)),
        new("onion", "ONION", "Лук", "SIPULI", 1m, 8m, 0.1m, 1.7m, 5m, 0m, null, false, (Unit.Piece, 90m)),
        new("salt", "SALT", "Сол", "SUOLA", 0m, 0m, 0m, 0m, 0m, 100m, null, true),
        new("black-pepper", "BLACK PEPPER", "Черен пипер", "MUSTAPIPPURI", 10m, 40m, 3m, 25m, 0.6m, 0m, null, true),
    ];

    /// <summary>Products whose mapping is seeded as Suggested, so the recipes using them come out Medium (butter: the 3-egg and 2-egg pancake-style recipes).</summary>
    private static readonly HashSet<string> SuggestedKeys = new(StringComparer.Ordinal) { "butter" };

    /// <summary>
    /// Calculates the nutrition of every seeded recipe (ExternalId "e2e:...") with the real calculator through the same ports the
    /// importer's <c>calc-nutrition</c> uses, so the e2e database holds High (all lines Confirmed), Medium (butter Suggested), Low
    /// (one unmapped line) and Unavailable (nothing mapped) values. Idempotent: an unchanged recipe is only touched when its input hash changed.
    /// </summary>
    public static async Task<int> SeedRecipeNutritionAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var ids = await db.Recipes.AsNoTracking()
            .Where(r => r.ExternalId != null && r.ExternalId.StartsWith(E2eSeeder.ExternalPrefix))
            .Select(r => r.Id)
            .ToListAsync(ct);
        var run = await NutritionRecalculationService.RunAsync(
            new NutritionInputReader(db), new RecipeNutritionStore(db), CookingYieldTableLoader.Load(), ids, NutritionTrigger.Import, dryRun: false, sink: null, ct);
        db.ChangeTracker.Clear();
        return run.Calculated;
    }

    public static async Task SeedAsync(FridgeForkDbContext db, IReadOnlyDictionary<string, Guid> productIds, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var info = new NutritionSourceInfo(SourceCode, "Admin-entered foods", "Cited by the admin who entered them", "FridgeFork admin (value and citation entered by hand)", "https://fridgefork.app", "seed");
        var parsed = Foods.Select(f => new ParsedFood
        {
            SourceFoodId = "e2e:" + f.Key,
            State = FoodState.Raw,
            EnergyKcal = EnergyFactors.Kcal(f.Protein, f.Carbs, f.Fat, f.Fibre, null, null, null),
            ProteinG = f.Protein,
            CarbohydrateG = f.Carbs,
            FatG = f.Fat,
            FibreG = f.Fibre,
            SugarsG = f.Sugars,
            SaltG = f.Salt,
            Names = [(Language.En, f.En), (Language.Bg, f.Bg), (Language.Fi, f.Fi)],
            Portions = BuildPortions(f),
        }).ToList();

        await NutritionSourceUpserter.UpsertAsync(db, info, parsed, now, dryRun: false, ct);

        var foodIds = await db.FoodNutrition.AsNoTracking()
            .Where(f => f.Source!.Code == SourceCode && f.SourceFoodId.StartsWith("e2e:"))
            .ToDictionaryAsync(f => f.SourceFoodId, f => f.Id, StringComparer.Ordinal, ct);
        var portions = await db.FoodPortions.AsNoTracking()
            .Where(p => foodIds.Values.Contains(p.FoodNutritionId))
            .ToListAsync(ct);

        foreach (var food in Foods)
        {
            if (!productIds.TryGetValue(food.Key, out var productId) || !foodIds.TryGetValue("e2e:" + food.Key, out var foodId))
            {
                continue;
            }

            var profile = await db.ProductNutritionProfiles.FirstOrDefaultAsync(p => p.ProductId == productId, ct);
            if (profile is null)
            {
                profile = new ProductNutritionProfile { ProductId = productId };
                db.ProductNutritionProfiles.Add(profile);
            }

            profile.FoodNutritionId = foodId;
            var suggested = SuggestedKeys.Contains(food.Key);
            profile.MatchStatus = suggested ? NutritionMatchStatus.Suggested : NutritionMatchStatus.Confirmed;
            profile.MatchMethod = suggested ? NutritionMatchMethod.Fuzzy : NutritionMatchMethod.Admin;
            profile.MatchScore = suggested ? 92 : 100;
            profile.IsNegligible = food.Negligible;
            profile.DensityGPerMl = food.GramsPerDl is { } dl ? dl / 100m : null;
            profile.DensitySource = food.GramsPerDl is null ? null : DensitySource.Portion;
            profile.ReviewedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            profile.UpdatedAt = profile.ReviewedAt.Value;

            foreach (var (unit, grams) in food.Pieces)
            {
                var weight = await db.ProductUnitWeights.FirstOrDefaultAsync(w => w.ProductId == productId && w.Unit == unit, ct);
                if (weight is null)
                {
                    weight = new ProductUnitWeight { ProductId = productId, Unit = unit };
                    db.ProductUnitWeights.Add(weight);
                }

                weight.GramsPerUnit = grams;
                weight.Source = UnitWeightSource.Admin;
                weight.Status = UnitWeightStatus.Confirmed;
                weight.FoodPortionId = portions.FirstOrDefault(p => p.FoodNutritionId == foodId && p.Unit == unit)?.Id;
            }
        }

        await db.SaveChangesAsync(ct);

        // The citation of admin foods is written once; the upserter does not touch it.
        await db.FoodNutrition
            .Where(f => f.Source!.Code == SourceCode && f.SourceFoodId.StartsWith("e2e:") && f.Citation == null)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Citation, Citation), ct);
    }

    private static List<ParsedPortion> BuildPortions(SeedFood food)
    {
        var list = new List<ParsedPortion>();
        if (food.GramsPerDl is { } dl)
        {
            list.Add(new ParsedPortion("DL", Unit.Millilitre, 100m, dl, 100m));
        }

        foreach (var (unit, grams) in food.Pieces)
        {
            list.Add(new ParsedPortion("seed:" + unit, unit, 1m, grams, null));
        }

        return list;
    }
}
