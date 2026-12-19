namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Energy conversion factors of Regulation (EU) No 1169/2011, Annex XIV, in kcal per gram (nutrition plan section 5.1,
/// decision D2: one rule for every source). Pure; no I/O.
/// <para>
/// Reference foods are stored with <c>FoodNutrition.EnergyKcal</c> already computed with these factors at import time,
/// so the recipe calculator sums the stored energy and never recomputes it. This class is the single home of the
/// factors for the importer's harmonisation (USDA, НЦОЗА, admin foods) and for checks.
/// </para>
/// </summary>
public static class EnergyFactors
{
    /// <summary>Protein: 4 kcal/g (17 kJ/g).</summary>
    public const decimal Protein = 4m;

    /// <summary>Available carbohydrate (EU definition, fibre excluded): 4 kcal/g (17 kJ/g).</summary>
    public const decimal AvailableCarbohydrate = 4m;

    /// <summary>Fat: 9 kcal/g (37 kJ/g).</summary>
    public const decimal Fat = 9m;

    /// <summary>Fibre: 2 kcal/g (8 kJ/g).</summary>
    public const decimal Fibre = 2m;

    /// <summary>Alcohol (ethanol): 7 kcal/g (29 kJ/g).</summary>
    public const decimal Alcohol = 7m;

    /// <summary>Organic acids: 3 kcal/g (13 kJ/g).</summary>
    public const decimal OrganicAcids = 3m;

    /// <summary>Polyols (sugar alcohols): 2.4 kcal/g (10 kJ/g).</summary>
    public const decimal Polyols = 2.4m;

    /// <summary>Kilojoules per kilocalorie (thermochemical calorie).</summary>
    public const decimal KjPerKcal = 4.184m;

    /// <summary>
    /// Energy per 100 g in kcal. Protein, available carbohydrate and fat are required: when any of them is null the
    /// energy cannot be computed and the result is null (never a partial sum). Fibre, alcohol, organic acids and polyols
    /// add their share when the source analysed them (null counts as 0 for these four).
    /// </summary>
    public static decimal? Kcal(
        decimal? protein,
        decimal? availableCarbohydrate,
        decimal? fat,
        decimal? fibre = null,
        decimal? alcohol = null,
        decimal? organicAcids = null,
        decimal? polyols = null)
    {
        if (protein is null || availableCarbohydrate is null || fat is null)
        {
            return null;
        }

        return (protein.Value * Protein)
            + (availableCarbohydrate.Value * AvailableCarbohydrate)
            + (fat.Value * Fat)
            + ((fibre ?? 0m) * Fibre)
            + ((alcohol ?? 0m) * Alcohol)
            + ((organicAcids ?? 0m) * OrganicAcids)
            + ((polyols ?? 0m) * Polyols);
    }

    /// <summary>Kilojoules to kilocalories (kJ ÷ 4.184).</summary>
    public static decimal KcalFromKj(decimal kj) => kj / KjPerKcal;

    /// <summary>
    /// Available carbohydrate from a "carbohydrate, by difference" value (USDA), which includes fibre:
    /// <c>by difference − fibre</c>, floored at 0. Null when the by-difference value is null. A null fibre counts as 0
    /// (the source did not analyse it; the by-difference value is then kept as it is).
    /// </summary>
    public static decimal? AvailableCarbohydrateFromByDifference(decimal? carbohydrateByDifference, decimal? fibre)
    {
        if (carbohydrateByDifference is null)
        {
            return null;
        }

        return Math.Max(0m, carbohydrateByDifference.Value - (fibre ?? 0m));
    }
}
