using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Nutrition;

/// <summary>
/// A reference food, harmonised to values per 100 g edible portion (plan section 5.1). Null means "not analysed",
/// never zero. Natural key: (<see cref="SourceId"/>, <see cref="SourceFoodId"/>).
/// </summary>
public class FoodNutrition : Entity
{
    public short SourceId { get; set; }

    public NutritionSource? Source { get; set; }

    /// <summary>The id in the source (Fineli FOODID, НЦОЗА OrigFdCd, ...).</summary>
    public required string SourceFoodId { get; set; }

    public FoodState State { get; set; }

    /// <summary>A prepared dish (Fineli FOODTYPE=DISH). Never used as a raw ingredient.</summary>
    public bool IsDish { get; set; }

    /// <summary>Edible portion of the source item, percent (Fineli EDPORT). Values are already per edible 100 g.</summary>
    public decimal? EdiblePercent { get; set; }

    /// <summary>Energy recomputed with the EU factors (Reg. 1169/2011 Annex XIV), kcal.</summary>
    public decimal? EnergyKcal { get; set; }

    /// <summary>The source's own energy converted to kcal, kept for QA. Null when the source has none.</summary>
    public decimal? SourceEnergyKcal { get; set; }

    public decimal? ProteinG { get; set; }

    /// <summary>Available carbohydrate (EU definition, fibre excluded).</summary>
    public decimal? CarbohydrateG { get; set; }

    public decimal? FatG { get; set; }

    public decimal? FibreG { get; set; }

    /// <summary>Total sugars.</summary>
    public decimal? SugarsG { get; set; }

    public decimal? AlcoholG { get; set; }

    public decimal? SaltG { get; set; }

    /// <summary>True when the recomputed and the source energy differ by more than 10 %.</summary>
    public bool IsEnergyFlagged { get; set; }

    /// <summary>Written citation of an admin-made food. Null for imported foods.</summary>
    public string? Citation { get; set; }

    public bool IsRetired { get; set; }

    public DateTime ImportedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<FoodNutritionName> Names { get; set; } = [];

    public List<FoodPortion> Portions { get; set; } = [];
}

/// <summary>A source name of a reference food, for matching.</summary>
public class FoodNutritionName : Entity
{
    public Guid FoodNutritionId { get; set; }

    public Language Lang { get; set; }

    public required string Name { get; set; }

    public bool IsAlias { get; set; }
}

/// <summary>A household measure of a reference food, in grams.</summary>
public class FoodPortion : Entity
{
    public Guid FoodNutritionId { get; set; }

    /// <summary>The source's text or code (for example <c>RKL</c>, <c>KPL_M</c>).</summary>
    public required string Description { get; set; }

    /// <summary>The unit when recognisable (tablespoon, teaspoon, piece, ...).</summary>
    public Unit? Unit { get; set; }

    /// <summary>How many of <see cref="Unit"/> (or of the source unit) the weight is for. 1 for a single piece or spoon, 1 for a decilitre.</summary>
    public decimal Amount { get; set; }

    public decimal GramWeight { get; set; }

    /// <summary>Volume of the measure in millilitres when it is a volume (DL 100, tablespoon 15, teaspoon 5). Density = GramWeight / MillilitreVolume.</summary>
    public decimal? MillilitreVolume { get; set; }
}
