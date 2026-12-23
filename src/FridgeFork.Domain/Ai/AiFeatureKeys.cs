namespace FridgeFork.Domain.Ai;

/// <summary>Stable keys of the AI-backed features that can be routed to a model.</summary>
public static class AiFeatureKeys
{
    public const string TranslateRecipes = "translate-recipes";
    public const string TranslateProducts = "translate-products";
    public const string TranslateUserRecipe = "translate-user-recipe";
    public const string ClassifyRecipes = "classify-recipes";
    public const string ClassifyProducts = "classify-products";
    public const string ClassifyProductDiets = "classify-product-diets";
    public const string ClassifyRecipeDiets = "classify-recipe-diets";
    public const string PickRecipePhoto = "pick-recipe-photo";
    public const string StructureRecipes = "structure-recipes";
    public const string DraftShopHints = "draft-shop-hints";
    public const string DetectFridgeProducts = "detect-fridge-products";
    public const string BulkTranslate = "bulk-translate";
    public const string BulkShopHints = "bulk-shop-hints";
    public const string DraftProductAllergens = "draft-product-allergens";

    public const string MatchProductNutrition = "match-product-nutrition";
    public const string VerifyRecipeServings = "verify-recipe-servings";
    public const string BulkVerifyServings = "bulk-verify-servings";

    public const string ClassifyDishTypes = "classify-dish-types";
    public const string ClassifyYieldGroups = "classify-yield-groups";

    public static IReadOnlyList<string> All { get; } =
    [
        TranslateRecipes, TranslateProducts, TranslateUserRecipe, ClassifyRecipes, ClassifyProducts,
        ClassifyProductDiets, ClassifyRecipeDiets, PickRecipePhoto, StructureRecipes, DraftShopHints,
        DetectFridgeProducts, BulkTranslate, BulkShopHints,
        DraftProductAllergens,
        MatchProductNutrition, VerifyRecipeServings, BulkVerifyServings,
        ClassifyDishTypes, ClassifyYieldGroups,
    ];

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}
