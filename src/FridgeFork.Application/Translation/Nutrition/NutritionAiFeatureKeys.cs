namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// Route keys of the nutrition AI features. They are plain strings, equal to what <c>FridgeFork.Domain.Ai.AiFeatureKeys</c> must hold
/// (domain-data adds the same three constants to <c>AiFeatureKeys</c> and to its <c>All</c> list; the catalogue-equals-keys parity
/// test needs both). Until then the catalogue reads them from here.
/// </summary>
public static class NutritionAiFeatureKeys
{
    /// <summary>Sync: the product to nutrition-food chooser. Primary Gemma, fallback gpt-6-luna-pro (the classification defaults). Its batch runs on <c>bulk-shop-hints</c>.</summary>
    public const string MatchProductNutrition = "match-product-nutrition";

    /// <summary>Sync: the servings verifier's retry route. Primary <c>openai/gpt-6-luna-pro</c>, NO fallback.</summary>
    public const string VerifyRecipeServings = "verify-recipe-servings";

    /// <summary>Batch: the servings verifier's bulk route. Primary <c>openai/gpt-6-luna-pro:batch</c>, NO fallback.</summary>
    public const string BulkVerifyServings = "bulk-verify-servings";

    /// <summary>Sync: the dish-type classifier. Primary Gemma, fallback gpt-6-luna-pro (the classification defaults). Its batch runs on <c>bulk-shop-hints</c>.</summary>
    public const string ClassifyDishTypes = "classify-dish-types";

    /// <summary>Sync: the product yield-group classifier. Primary Gemma, fallback gpt-6-luna-pro. Its batch runs on <c>bulk-shop-hints</c>.</summary>
    public const string ClassifyYieldGroups = "classify-yield-groups";
}
