namespace FridgeFork.Domain.Nutrition;

/// <summary>How a reference food was prepared. Products map to <see cref="Raw"/> foods by default.</summary>
public enum FoodState
{
    Unknown = 0,
    Raw = 1,
    Cooked = 2,
    Prepared = 3,
}

/// <summary>Review state of a product's match to a reference food.</summary>
public enum NutritionMatchStatus
{
    Unmatched = 0,
    Suggested = 1,
    Confirmed = 2,
    NoMatch = 3,
}

/// <summary>How a product was matched to a reference food.</summary>
public enum NutritionMatchMethod
{
    Exact = 0,
    Synonym = 1,
    Fuzzy = 2,
    Ai = 3,
    Admin = 4,
}

/// <summary>Where a product's density (g per ml) came from.</summary>
public enum DensitySource
{
    Portion = 0,
    Default = 1,
    Admin = 2,
}

/// <summary>Where a countable unit's weight came from.</summary>
public enum UnitWeightSource
{
    Portion = 0,
    TypicalPack = 1,
    Admin = 2,
}

/// <summary>Review state of a unit weight. Only Confirmed weights count as source- or admin-grade.</summary>
public enum UnitWeightStatus
{
    Suggested = 0,
    Confirmed = 1,
}

/// <summary>How much a recipe's nutrition can be trusted (plan section 5.4).</summary>
public enum NutritionStatus
{
    Unavailable = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <summary>What caused a recipe's nutrition to be recalculated.</summary>
public enum NutritionTrigger
{
    Import = 0,
    Edit = 1,
    Mapping = 2,
    Version = 3,
    Admin = 4,
}
