using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>A reference food with the extras of the detail view.</summary>
internal sealed record NutritionFoodRow(
    FoodSummaryRecord Summary,
    string SourceName,
    decimal? SourceEnergyKcal,
    decimal? AlcoholG,
    string? Citation,
    DateTime UpdatedAt);

/// <summary>Reads reference foods as <see cref="FoodSummaryRecord"/> / <see cref="FoodDetailRecord"/> (one definition for the queue, the detail, the search and the candidates).</summary>
internal static class NutritionFoodRows
{
    // Contains() is parameterised; 1,000 ids per query stays well inside SQL Server's 2,100-parameter limit.
    private const int ChunkSize = 1000;

    /// <summary>The foods with these ids (unknown ids are left out); a fixed two queries per 1,000 ids.</summary>
    public static async Task<Dictionary<Guid, NutritionFoodRow>> LoadAsync(
        FridgeForkDbContext db, IReadOnlyCollection<Guid> foodIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, NutritionFoodRow>(foodIds.Count);
        foreach (var chunk in foodIds.Distinct().Chunk(ChunkSize))
        {
            var foods = await db.FoodNutrition.AsNoTracking()
                .Where(f => chunk.Contains(f.Id))
                .Select(f => new
                {
                    f.Id,
                    SourceCode = f.Source!.Code,
                    SourceName = f.Source!.Name,
                    f.SourceFoodId,
                    f.State,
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
                    f.SourceEnergyKcal,
                    f.AlcoholG,
                    f.Citation,
                    f.UpdatedAt,
                })
                .ToListAsync(cancellationToken);

            var names = (await db.FoodNutritionNames.AsNoTracking()
                .Where(n => chunk.Contains(n.FoodNutritionId))
                .Select(n => new { n.FoodNutritionId, n.Lang, n.Name, n.IsAlias })
                .ToListAsync(cancellationToken))
                .GroupBy(n => n.FoodNutritionId)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var f in foods)
            {
                var own = names.GetValueOrDefault(f.Id) ?? [];
                string? Pick(Language lang) => own
                    .Where(n => n.Lang == lang)
                    .OrderBy(n => n.IsAlias)
                    .ThenBy(n => n.Name, StringComparer.Ordinal)
                    .Select(n => n.Name)
                    .FirstOrDefault();

                var summary = new FoodSummaryRecord(
                    f.Id,
                    f.SourceCode,
                    f.SourceFoodId,
                    f.State,
                    f.IsDish,
                    f.IsEnergyFlagged,
                    f.IsRetired,
                    Pick(Language.Bg),
                    Pick(Language.En),
                    Pick(Language.Fi),
                    new NutrientValues(f.EnergyKcal, f.ProteinG, f.CarbohydrateG, f.FatG, f.FibreG, f.SugarsG, f.SaltG));
                result[f.Id] = new NutritionFoodRow(summary, f.SourceName, f.SourceEnergyKcal, f.AlcoholG, f.Citation, f.UpdatedAt);
            }
        }

        return result;
    }

    /// <summary>One food in full (values, names, flags, every portion by description), or null when unknown.</summary>
    public static async Task<FoodDetailRecord?> DetailAsync(FridgeForkDbContext db, Guid foodId, CancellationToken cancellationToken)
    {
        var rows = await LoadAsync(db, [foodId], cancellationToken);
        if (!rows.TryGetValue(foodId, out var row))
        {
            return null;
        }

        var portions = (await db.FoodPortions.AsNoTracking()
            .Where(p => p.FoodNutritionId == foodId)
            .OrderBy(p => p.Description).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Description, p.Unit, p.Amount, p.GramWeight, p.MillilitreVolume })
            .ToListAsync(cancellationToken))
            .Select(p => new FoodPortionRecord(p.Id, p.Description, p.Unit, p.Amount, p.GramWeight, p.MillilitreVolume))
            .ToList();

        return new FoodDetailRecord(row.Summary, row.SourceName, row.SourceEnergyKcal, row.AlcoholG, row.Citation, portions, row.UpdatedAt);
    }

    /// <summary>Escapes <c>\</c>, <c>%</c>, <c>_</c> and <c>[</c> for <c>LIKE ... ESCAPE '\'</c>.</summary>
    public static string EscapeLike(string text) => text
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal)
        .Replace("[", "\\[", StringComparison.Ordinal);
}
