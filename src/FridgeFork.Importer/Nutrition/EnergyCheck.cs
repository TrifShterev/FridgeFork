namespace FridgeFork.Importer.Nutrition;

/// <summary>Compares the energy recomputed with <c>EnergyFactors</c> (EU factors, plan D2) with a source's own energy.</summary>
internal static class EnergyCheck
{
    /// <summary>Relative gap above which the informational band applies.</summary>
    public const decimal InfoRelativeThreshold = 0.05m;

    /// <summary>The informational band also needs an absolute gap above this many kcal per 100 g.</summary>
    public const decimal InfoAbsoluteKcal = 5m;

    /// <summary>Relative gap above which a food is flagged (and the calculator skips it).</summary>
    public const decimal FlagRelativeThreshold = 0.10m;

    /// <summary>The flag also needs an absolute gap above this many kcal per 100 g, so low-energy foods
    /// (vegetables, fruit) are not flagged for Atwater vs EU factor differences such as fibre at 2 kcal/g.</summary>
    public const decimal FlagAbsoluteKcal = 10m;

    /// <summary>Relative difference between two energies. Above5 needs more than 5 % and more than 5 kcal; Above10 (the flag) needs more than 10 % and more than 10 kcal. All comparisons are strict.</summary>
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
        return (relative,
            relative > InfoRelativeThreshold && diff > InfoAbsoluteKcal,
            relative > FlagRelativeThreshold && diff > FlagAbsoluteKcal);
    }
}
