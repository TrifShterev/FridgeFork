namespace FridgeFork.Domain.Nutrition;

/// <summary>1:1 with <c>Product</c>: which reference food it maps to, and the density used for volume units.</summary>
public class ProductNutritionProfile
{
    public Guid ProductId { get; set; }

    public Guid? FoodNutritionId { get; set; }

    public FoodNutrition? Food { get; set; }

    public NutritionMatchStatus MatchStatus { get; set; } = NutritionMatchStatus.Unmatched;

    public NutritionMatchMethod? MatchMethod { get; set; }

    /// <summary>0 to 100.</summary>
    public int? MatchScore { get; set; }

    /// <summary>The AI's confidence ("high"/"low"). Kept after confirmation.</summary>
    public string? AiConfidence { get; set; }

    /// <summary>The AI's short reason (plain text, at most 200 characters).</summary>
    public string? AiReason { get; set; }

    /// <summary>Salt, pepper, dried spices and the like: an unquantified line costs nothing.</summary>
    public bool IsNegligible { get; set; }

    public decimal? DensityGPerMl { get; set; }

    public DensitySource? DensitySource { get; set; }

    /// <summary>Grams assumed for one recipe line of this product that has no amount (to taste, unspecified).</summary>
    public decimal? DefaultAmountGrams { get; set; }

    /// <summary>Grams of this product that count as one serving when a recipe uses it whole (a Piece or no amount), e.g. a fish portion.</summary>
    public decimal? PortionGramsPerServing { get; set; }

    /// <summary>The food group of the weight yield factor (final-weight plan section 2.6). Null = unresolved.</summary>
    public YieldGroup? YieldGroup { get; set; }

    public LabelSource? YieldGroupSource { get; set; }

    public LabelConfidence? YieldGroupConfidence { get; set; }

    /// <summary>Reviewing admin. No FK; cleared when that account is erased.</summary>
    public Guid? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
