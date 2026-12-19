using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>A source food after parsing and harmonisation, ready to upsert.</summary>
internal sealed class ParsedFood
{
    public required string SourceFoodId { get; init; }

    public FoodState State { get; init; }

    public bool IsDish { get; init; }

    public decimal? EdiblePercent { get; init; }

    public decimal? EnergyKcal { get; init; }

    public decimal? SourceEnergyKcal { get; init; }

    public decimal? ProteinG { get; init; }

    public decimal? CarbohydrateG { get; init; }

    public decimal? FatG { get; init; }

    public decimal? FibreG { get; init; }

    public decimal? SugarsG { get; init; }

    public decimal? AlcoholG { get; init; }

    public decimal? SaltG { get; init; }

    public bool IsEnergyFlagged { get; init; }

    public List<(Language Lang, string Name)> Names { get; init; } = [];

    public List<ParsedPortion> Portions { get; init; } = [];
}

internal sealed record ParsedPortion(string Description, Unit? Unit, decimal Amount, decimal GramWeight, decimal? MillilitreVolume);

/// <summary>What a source parse found, for the import report.</summary>
internal sealed class ParseReport
{
    public int Foods { get; set; }

    public int Dishes { get; set; }

    public int EnergyAbove5 { get; set; }

    public int EnergyAbove10 { get; set; }

    public int WithoutEnergy { get; set; }

    public List<string> Flagged { get; } = [];

    public List<string> Notes { get; } = [];

    /// <summary>Foods without any nutrient value (USDA), not imported.</summary>
    public int SkippedFoods { get; set; }

    /// <summary>Source portions that could not be mapped cleanly to a volume or piece (USDA), not imported.</summary>
    public int SkippedPortions { get; set; }
}
