namespace FridgeFork.Domain.Nutrition;

/// <summary>The stored result of the nutrition calculation: whole-recipe values at <see cref="BaseServings"/>.</summary>
public class RecipeNutrition
{
    public Guid RecipeId { get; set; }

    public int CalcVersion { get; set; }

    /// <summary>SHA-256 of the inputs (lines, servings, final weight, profile versions): 32 bytes.</summary>
    public byte[] InputHash { get; set; } = [];

    public NutritionStatus Status { get; set; }

    public decimal? EnergyKcal { get; set; }

    public decimal? ProteinG { get; set; }

    public decimal? CarbohydrateG { get; set; }

    public decimal? FatG { get; set; }

    public decimal? FibreG { get; set; }

    public decimal? SugarsG { get; set; }

    public decimal? SaltG { get; set; }

    /// <summary>The estimated weight of the finished dish in grams at the last calculation, or null. An entered <c>Recipe.FinalWeightGrams</c> wins over it.</summary>
    public decimal? EstimatedFinalWeightGrams { get; set; }

    /// <summary>The servings the values were calculated for (snapshot).</summary>
    public int BaseServings { get; set; }

    /// <summary>JSON <c>[{position, productId, reason}]</c> of excluded lines, at most 2 KB.</summary>
    public string? ExcludedJson { get; set; }

    public int LinesTotal { get; set; }

    public int LinesCalculated { get; set; }

    public bool IsStale { get; set; }

    /// <summary>A plausibility rule fired and no valid Admin acceptance covers it, so the values are not shown publicly.</summary>
    public bool NeedsReview { get; set; }

    /// <summary>The rules that fired at the last calculation, whether or not an Admin accepted them.</summary>
    public RecipeReviewRules ReviewRules { get; set; }

    /// <summary>When an Admin accepted the values despite the rules, or null.</summary>
    public DateTime? ReviewAcceptedAt { get; set; }

    /// <summary>The Admin who accepted them (no FK; cleared by the account eraser).</summary>
    public Guid? ReviewAcceptedBy { get; set; }

    /// <summary>The rules that were accepted.</summary>
    public RecipeReviewRules? ReviewAcceptedRules { get; set; }

    /// <summary>The energy per serving that was accepted.</summary>
    public decimal? ReviewAcceptedKcalPerServing { get; set; }

    public DateTime CalculatedAt { get; set; }

    /// <summary>When the row was last marked stale. A recalculation that started before this moment keeps <see cref="IsStale"/>.</summary>
    public DateTime? StaleSince { get; set; }

    /// <summary>An Admin hid this recipe's nutrition. Recalculation never touches it (unlike <see cref="NeedsReview"/>), and accepting a review does not override it.</summary>
    public bool HiddenByAdmin { get; set; }

    public DateTime? HiddenAt { get; set; }

    /// <summary>The Admin who hid it (no FK; cleared by the account eraser).</summary>
    public Guid? HiddenBy { get; set; }
}

/// <summary>One past calculation result of a recipe. Pruned to the last 10 per recipe.</summary>
public class RecipeNutritionHistory
{
    public Guid Id { get; set; }

    public Guid RecipeId { get; set; }

    public int CalcVersion { get; set; }

    public NutritionStatus Status { get; set; }

    public decimal? EnergyKcal { get; set; }

    public NutritionTrigger Trigger { get; set; }

    public DateTime CalculatedAt { get; set; }
}
