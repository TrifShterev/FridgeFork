namespace FridgeFork.Importer.Nutrition;

/// <summary>Compares the energy recomputed with <c>EnergyFactors</c> (EU factors, plan D2) with a source's own energy.</summary>
internal static class EnergyCheck
{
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
