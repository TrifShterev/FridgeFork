using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Shared by <see cref="RecipeDetailReader"/> and <see cref="RecipeNutritionAdminStore"/>: the <c>RecipeNutrition</c> row as
/// a flat projection (so it rides in the recipe's own query) and the credit-line source codes.
/// </summary>
internal sealed class RecipeNutritionRaw
{
    public int CalcVersion { get; init; }

    public NutritionStatus Status { get; init; }

    public decimal? EnergyKcal { get; init; }

    public decimal? ProteinG { get; init; }

    public decimal? CarbohydrateG { get; init; }

    public decimal? FatG { get; init; }

    public decimal? FibreG { get; init; }

    public decimal? SugarsG { get; init; }

    public decimal? SaltG { get; init; }

    public decimal? EstimatedFinalWeightGrams { get; init; }

    public int BaseServings { get; init; }

    public string? ExcludedJson { get; init; }

    public int LinesTotal { get; init; }

    public int LinesCalculated { get; init; }

    public bool IsStale { get; init; }

    public bool NeedsReview { get; init; }

    public bool HiddenByAdmin { get; init; }

    public DateTime CalculatedAt { get; init; }

    public DateTime? StaleSince { get; init; }

    public DateTime? HiddenAt { get; init; }

    public Guid? HiddenBy { get; init; }

    public RecipeReviewRules ReviewRules { get; init; }

    public RecipeReviewRules? ReviewAcceptedRules { get; init; }

    public decimal? ReviewAcceptedKcalPerServing { get; init; }

    public DateTime? ReviewAcceptedAt { get; init; }
}

internal static class RecipeNutritionProjection
{
    /// <summary>The row of one recipe, read as its own cheap keyed query (awaited after the recipe query, so no reader is left open).</summary>
    public static Task<RecipeNutritionRaw?> RowAsync(FridgeForkDbContext db, Guid recipeId, CancellationToken cancellationToken) =>
        db.RecipeNutrition.AsNoTracking().Where(n => n.RecipeId == recipeId)
            .Select(n => new RecipeNutritionRaw
            {
                CalcVersion = n.CalcVersion,
                Status = n.Status,
                EnergyKcal = n.EnergyKcal,
                ProteinG = n.ProteinG,
                CarbohydrateG = n.CarbohydrateG,
                FatG = n.FatG,
                FibreG = n.FibreG,
                SugarsG = n.SugarsG,
                SaltG = n.SaltG,
                EstimatedFinalWeightGrams = n.EstimatedFinalWeightGrams,
                BaseServings = n.BaseServings,
                ExcludedJson = n.ExcludedJson,
                LinesTotal = n.LinesTotal,
                LinesCalculated = n.LinesCalculated,
                IsStale = n.IsStale,
                NeedsReview = n.NeedsReview,
                HiddenByAdmin = n.HiddenByAdmin,
                CalculatedAt = n.CalculatedAt,
                StaleSince = n.StaleSince,
                HiddenAt = n.HiddenAt,
                HiddenBy = n.HiddenBy,
                ReviewRules = n.ReviewRules,
                ReviewAcceptedRules = n.ReviewAcceptedRules,
                ReviewAcceptedKcalPerServing = n.ReviewAcceptedKcalPerServing,
                ReviewAcceptedAt = n.ReviewAcceptedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Distinct source codes of the foods mapped (Suggested or Confirmed) to the products of the non-optional lines, ordinal order.</summary>
    public static async Task<IReadOnlyList<string>> SourceCodesAsync(FridgeForkDbContext db, Guid recipeId, CancellationToken cancellationToken)
    {
        var codes = await (
                from i in db.RecipeIngredients.AsNoTracking()
                join p in db.ProductNutritionProfiles on i.ProductId equals p.ProductId
                join f in db.FoodNutrition on p.FoodNutritionId equals f.Id
                where i.RecipeId == recipeId
                    && !i.IsOptional
                    && (p.MatchStatus == NutritionMatchStatus.Suggested || p.MatchStatus == NutritionMatchStatus.Confirmed)
                select f.Source!.Code)
            .Distinct()
            .ToListAsync(cancellationToken);
        codes.Sort(StringComparer.Ordinal);
        return codes;
    }

    public static RecipeNutritionRecord ToRecord(RecipeNutritionRaw n, int? finalWeightGrams, IReadOnlyList<string> sourceCodes)
    {
        var total = n.EnergyKcal is null && n.ProteinG is null && n.CarbohydrateG is null && n.FatG is null
            && n.FibreG is null && n.SugarsG is null && n.SaltG is null
            ? null
            : new NutrientValues(n.EnergyKcal, n.ProteinG, n.CarbohydrateG, n.FatG, n.FibreG, n.SugarsG, n.SaltG);
        return new RecipeNutritionRecord(
            n.CalcVersion, n.Status, total, n.BaseServings, n.ExcludedJson, n.LinesTotal, n.LinesCalculated,
            n.IsStale, n.NeedsReview, n.HiddenByAdmin, n.CalculatedAt, sourceCodes)
        {
            FinalWeightGrams = finalWeightGrams,
            EstimatedFinalWeightGrams = n.EstimatedFinalWeightGrams,
            StaleSince = n.StaleSince,
            HiddenAt = n.HiddenAt,
            HiddenBy = n.HiddenBy,
            ReviewRules = n.ReviewRules,
            ReviewAcceptance = RecipeReviewAcceptance.From(n.ReviewAcceptedRules, n.ReviewAcceptedKcalPerServing),
            ReviewAcceptedAt = n.ReviewAcceptedAt,
        };
    }
}
