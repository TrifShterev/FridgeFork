using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="INutritionInputReader"/>: a read-only, no-tracking snapshot of what the nutrition calculator needs for a
/// batch of recipes. Round trips: recipes, lines, then per chunk of 1,000 ids products, profiles, unit weights, foods and
/// portions. Never one query per recipe or product.
/// </summary>
public sealed class NutritionInputReader(FridgeForkDbContext db) : INutritionInputReader
{
    // Contains() is parameterised; 1,000 ids per query stays well inside SQL Server's 2,100-parameter limit.
    private const int ChunkSize = 1000;

    public async Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return NutritionInputBatch.Empty;
        }

        var ids = recipeIds.Distinct().ToArray();

        var recipes = new List<(Guid Id, int BaseServings, int? FinalWeightGrams, DishType? DishType)>();
        var lines = new Dictionary<Guid, List<NutritionLineInput>>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var rows = await db.Recipes.AsNoTracking()
                .Where(r => chunk.Contains(r.Id))
                .Select(r => new { r.Id, r.BaseServings, r.FinalWeightGrams, r.DishType, r.DishTypeSource, r.DishTypeConfidence })
                .ToListAsync(cancellationToken);
            recipes.AddRange(rows.Select(r => (r.Id, r.BaseServings, r.FinalWeightGrams, NutritionLabel.Effective(r.DishType, r.DishTypeSource, r.DishTypeConfidence))));

            var lineRows = await db.RecipeIngredients.AsNoTracking()
                .Where(i => chunk.Contains(i.RecipeId))
                .Select(i => new { i.Id, i.RecipeId, i.Position, i.ProductId, i.Quantity, i.IsOptional })
                .ToListAsync(cancellationToken);

            // Bg and En notes of the chunk's lines in one batch (the frying note is written in either language).
            var notes = new Dictionary<Guid, List<string>>();
            var noteRows = await (from t in db.RecipeIngredientTranslations.AsNoTracking()
                                  join i in db.RecipeIngredients.AsNoTracking() on t.RecipeIngredientId equals i.Id
                                  where chunk.Contains(i.RecipeId) && (t.Lang == Language.Bg || t.Lang == Language.En)
                                  orderby t.Lang
                                  select new { t.RecipeIngredientId, t.Note })
                .ToListAsync(cancellationToken);
            foreach (var n in noteRows.Where(n => !string.IsNullOrWhiteSpace(n.Note)))
            {
                if (!notes.TryGetValue(n.RecipeIngredientId, out var nl))
                {
                    notes[n.RecipeIngredientId] = nl = [];
                }

                nl.Add(n.Note);
            }

            foreach (var row in lineRows)
            {
                if (!lines.TryGetValue(row.RecipeId, out var list))
                {
                    lines[row.RecipeId] = list = [];
                }

                list.Add(new NutritionLineInput(row.Position, row.ProductId, row.Quantity, row.IsOptional,
                    notes.TryGetValue(row.Id, out var lineNotes) ? string.Join(" | ", lineNotes) : null));
            }
        }

        var recipeInputs = recipes
            .OrderBy(r => r.Id)
            .Select(r => new NutritionRecipeInput(
                r.Id,
                r.BaseServings,
                r.FinalWeightGrams,
                lines.TryGetValue(r.Id, out var l) ? l.OrderBy(x => x.Position).ToList() : [],
                r.DishType))
            .ToList();

        var productIds = recipeInputs.SelectMany(r => r.Lines).Select(l => l.ProductId).Distinct().ToArray();
        var products = await ReadProductsAsync(productIds, cancellationToken);
        return new NutritionInputBatch(recipeInputs, products);
    }

    /// <summary>The calculator input of each product (profile, food, unit weights, reviewed pack); also used by the review store.</summary>
    internal async Task<Dictionary<Guid, NutritionProductInput>> ReadProductsAsync(Guid[] productIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, NutritionProductInput>(productIds.Length);
        foreach (var chunk in productIds.Chunk(ChunkSize))
        {
            var packs = await db.Products.AsNoTracking()
                .Where(p => chunk.Contains(p.Id))
                .Select(p => new { p.Id, p.TypicalPack, p.TypicalPackStatus })
                .ToListAsync(ct);

            var profiles = await db.ProductNutritionProfiles.AsNoTracking()
                .Where(p => chunk.Contains(p.ProductId))
                .Select(p => new { p.ProductId, p.MatchStatus, p.IsNegligible, p.DensityGPerMl, p.DensitySource, p.DefaultAmountGrams, p.PortionGramsPerServing, p.FoodNutritionId, p.UpdatedAt, p.YieldGroup, p.YieldGroupSource, p.YieldGroupConfidence })
                .ToListAsync(ct);

            var weights = (await db.ProductUnitWeights.AsNoTracking()
                .Where(w => chunk.Contains(w.ProductId))
                .Select(w => new { w.ProductId, w.Unit, w.GramsPerUnit, w.Source, w.Status })
                .ToListAsync(ct))
                .GroupBy(w => w.ProductId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<NutritionUnitWeightInput>)g.Select(x => new NutritionUnitWeightInput(x.Unit, x.GramsPerUnit, x.Source, x.Status)).ToList());

            var foods = await ReadFoodsAsync(profiles.Where(p => p.FoodNutritionId != null).Select(p => p.FoodNutritionId!.Value).Distinct().ToArray(), ct);
            var profileByProduct = profiles.ToDictionary(p => p.ProductId);

            foreach (var product in packs)
            {
                // Only a reviewed pack counts (Reviewed = ShopHintStatus.Reviewed); anything else is unknown.
                var pack = product.TypicalPackStatus == FridgeFork.Domain.Retailers.ShopHintStatus.Reviewed ? product.TypicalPack : null;
                weights.TryGetValue(product.Id, out var unitWeights);
                if (!profileByProduct.TryGetValue(product.Id, out var profile))
                {
                    result[product.Id] = NutritionProductInput.Unprofiled(product.Id) with { UnitWeights = unitWeights ?? [], ReviewedTypicalPack = pack };
                    continue;
                }

                NutritionFoodInput? food = null;
                if (profile.FoodNutritionId is { } foodId)
                {
                    foods.TryGetValue(foodId, out food);
                }

                result[product.Id] = new NutritionProductInput(
                    product.Id,
                    profile.MatchStatus,
                    profile.IsNegligible,
                    profile.DensityGPerMl,
                    profile.DensitySource,
                    food,
                    unitWeights ?? [],
                    pack,
                    profile.UpdatedAt,
                    profile.DefaultAmountGrams,
                    profile.PortionGramsPerServing,
                    NutritionLabel.Effective(profile.YieldGroup, profile.YieldGroupSource, profile.YieldGroupConfidence));
            }
        }

        return result;
    }

    private async Task<Dictionary<Guid, NutritionFoodInput>> ReadFoodsAsync(Guid[] foodIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, NutritionFoodInput>(foodIds.Length);
        foreach (var chunk in foodIds.Chunk(ChunkSize))
        {
            var foods = await db.FoodNutrition.AsNoTracking()
                .Where(f => chunk.Contains(f.Id))
                .Select(f => new
                {
                    f.Id,
                    SourceCode = f.Source!.Code,
                    f.IsDish,
                    f.IsEnergyFlagged,
                    f.IsRetired,
                    f.EnergyKcal,
                    f.ProteinG,
                    f.CarbohydrateG,
                    f.FatG,
                    f.FibreG,
                    f.SugarsG,
                    f.SaltG,
                    f.UpdatedAt,
                })
                .ToListAsync(ct);

            var portions = (await db.FoodPortions.AsNoTracking()
                .Where(p => chunk.Contains(p.FoodNutritionId))
                .OrderBy(p => p.FoodNutritionId).ThenBy(p => p.Description)
                .Select(p => new { p.FoodNutritionId, p.Description, p.Unit, p.Amount, p.GramWeight, p.MillilitreVolume })
                .ToListAsync(ct))
                .GroupBy(p => p.FoodNutritionId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<NutritionPortionInput>)g.Select(x => new NutritionPortionInput(x.Description, x.Unit, x.Amount, x.GramWeight, x.MillilitreVolume)).ToList());

            foreach (var f in foods)
            {
                result[f.Id] = new NutritionFoodInput(
                    f.Id,
                    f.SourceCode,
                    f.IsDish,
                    f.IsEnergyFlagged,
                    f.IsRetired,
                    new NutrientValues(f.EnergyKcal, f.ProteinG, f.CarbohydrateG, f.FatG, f.FibreG, f.SugarsG, f.SaltG),
                    portions.TryGetValue(f.Id, out var list) ? list : [],
                    f.UpdatedAt);
            }
        }

        return result;
    }
}
