namespace FridgeFork.Importer.Nutrition;

/// <summary>Energy conversion factors of Regulation (EU) 1169/2011 Annex XIV (kcal per gram), applied to every source (plan D2).</summary>
internal static class EuEnergy
{
    public const decimal Protein = 4m;
    public const decimal AvailableCarbohydrate = 4m;
    public const decimal Fat = 9m;
    public const decimal Fibre = 2m;
    public const decimal Alcohol = 7m;
    public const decimal OrganicAcids = 3m;
    public const decimal Polyols = 2.4m;

    public const decimal KjPerKcal = 4.184m;

    /// <summary>
    /// Energy per 100 g in kcal. Protein, fat and available carbohydrate are required (null = cannot be computed);
    /// the other components add their share when the source analysed them.
    /// </summary>
    public static decimal? Kcal(decimal? protein, decimal? carbohydrate, decimal? fat, decimal? fibre, decimal? alcohol, decimal? organicAcids, decimal? polyols)
    {
        if (protein is null || carbohydrate is null || fat is null)
        {
            return null;
        }

        return protein.Value * Protein
            + carbohydrate.Value * AvailableCarbohydrate
            + fat.Value * Fat
            + (fibre ?? 0m) * Fibre
            + (alcohol ?? 0m) * Alcohol
            + (organicAcids ?? 0m) * OrganicAcids
            + (polyols ?? 0m) * Polyols;
    }

    /// <summary>Relative difference between two energies; flagged above 10 % (and more than 1 kcal, to ignore rounding noise at tiny values).</summary>
    public static (decimal? RelativeDifference, bool Above5, bool Above10) Compare(decimal? computed, decimal? source)
    {
        if (computed is null || source is null)
        {
            return (null, false, false);
        }

        var diff = Math.Abs(computed.Value - source.Value);
        var basis = Math.Max(Math.Abs(computed.Value), Math.Abs(source.Value));
        if (basis == 0m)
        {
            return (0m, false, false);
        }

        var relative = diff / basis;
        return (relative, relative > 0.05m && diff > 1m, relative > 0.10m && diff > 1m);
    }
}
