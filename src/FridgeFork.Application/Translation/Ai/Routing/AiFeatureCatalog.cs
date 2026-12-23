using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>Which fixed canary fixture a feature's model test runs. See <c>AiModelTester</c>.</summary>
public enum AiCanaryKind
{
    None = 0,
    RecipeTranslation = 1,
    UserRecipeTranslation = 2,
    ProductTranslation = 3,
    RecipeClassification = 4,
    ProductClassification = 5,
    ProductDietClassification = 6,
    RecipeDietClassification = 7,
    PhotoPick = 8,
    Structuring = 9,
    ShopHints = 10,
    Vision = 11,
    ProductAllergens = 12,
}

/// <summary>
/// What the code knows about one routable feature (the part that is not data): which <see cref="AiTask"/> it serves, its mode,
/// whether it runs inside a user's request, whether it needs image input, the minimum model context, and its canary.
/// </summary>
/// <param name="Key">One of <see cref="AiFeatureKeys"/>.</param>
/// <param name="Task">The synchronous task the feature serves; null for batch features.</param>
/// <param name="Mode">Sync (chat completions) or Batch (the provider batch API).</param>
/// <param name="UserFacing">Runs inside a user's HTTP request: the route's total timeout is one overall budget for primary plus fallback.</param>
/// <param name="NeedsImage">The model must accept image input; the route's image-first and reasoning-off flags apply.</param>
/// <param name="MinContextLength">The smallest context window (tokens) the feature's prompts and answers need. Checked only when the model's is known.</param>
/// <param name="CanBeEnabled">False for a feature that is reserved but not built (none today).</param>
/// <param name="Canary">The fixture the model test runs.</param>
/// <param name="FallbackAllowed">False when the route must never have a fallback model (the servings verifier: a Gemma fallback would make the check depend on the model that made the original estimate). <see cref="AiCompatibilityChecker"/> refuses a fallback on such a feature.</param>
public sealed record AiFeatureInfo(
    string Key,
    AiTask? Task,
    AiExecutionMode Mode,
    bool UserFacing,
    bool NeedsImage,
    int MinContextLength,
    bool CanBeEnabled,
    AiCanaryKind Canary,
    bool FallbackAllowed = true)
{
    public bool IsBatch => Mode == AiExecutionMode.Batch;
}

/// <summary>The fixed table of routable features, one entry per <see cref="AiFeatureKeys"/> constant.</summary>
public static class AiFeatureCatalog
{
    // Minimum context windows are conservative lower bounds for the biggest prompt plus answer of each feature (tunable).
    private const int Small = 16_384;
    private const int Medium = 32_768;
    private const int Large = 65_536;

    public static IReadOnlyList<AiFeatureInfo> All { get; } =
    [
        new(AiFeatureKeys.TranslateRecipes, AiTask.TranslateRecipes, AiExecutionMode.Sync, false, false, Large, true, AiCanaryKind.RecipeTranslation),
        new(AiFeatureKeys.TranslateProducts, AiTask.TranslateProducts, AiExecutionMode.Sync, false, false, Medium, true, AiCanaryKind.ProductTranslation),
        new(AiFeatureKeys.TranslateUserRecipe, AiTask.TranslateUserRecipe, AiExecutionMode.Sync, true, false, Large, true, AiCanaryKind.UserRecipeTranslation),
        new(AiFeatureKeys.ClassifyRecipes, AiTask.ClassifyRecipes, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.RecipeClassification),
        new(AiFeatureKeys.ClassifyProducts, AiTask.ClassifyProducts, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.ProductClassification),
        new(AiFeatureKeys.ClassifyProductDiets, AiTask.ClassifyProductDiets, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.ProductDietClassification),
        new(AiFeatureKeys.ClassifyRecipeDiets, AiTask.ClassifyRecipeDiets, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.RecipeDietClassification),
        new(AiFeatureKeys.PickRecipePhoto, AiTask.PickRecipePhoto, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.PhotoPick),
        new(AiFeatureKeys.StructureRecipes, AiTask.StructureRecipes, AiExecutionMode.Sync, false, false, Large, true, AiCanaryKind.Structuring),
        new(AiFeatureKeys.DraftShopHints, AiTask.DraftShopHints, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.ShopHints),
        new(AiFeatureKeys.DraftProductAllergens, AiTask.DraftProductAllergens, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.ProductAllergens),
        new(AiFeatureKeys.DetectFridgeProducts, AiTask.DetectFridgeProducts, AiExecutionMode.Sync, true, true, Small, true, AiCanaryKind.Vision),
        new(AiFeatureKeys.BulkTranslate, null, AiExecutionMode.Batch, false, false, Large, true, AiCanaryKind.RecipeTranslation),
        new(AiFeatureKeys.BulkShopHints, null, AiExecutionMode.Batch, false, false, Small, true, AiCanaryKind.ShopHints),
        new(NutritionAiFeatureKeys.MatchProductNutrition, AiTask.MatchProductNutrition, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.None),
        new(NutritionAiFeatureKeys.VerifyRecipeServings, AiTask.VerifyRecipeServings, AiExecutionMode.Sync, false, false, Medium, true, AiCanaryKind.None, FallbackAllowed: false),
        new(NutritionAiFeatureKeys.BulkVerifyServings, null, AiExecutionMode.Batch, false, false, Medium, true, AiCanaryKind.None, FallbackAllowed: false),
        new(NutritionAiFeatureKeys.ClassifyDishTypes, AiTask.ClassifyDishTypes, AiExecutionMode.Sync, false, false, Large, true, AiCanaryKind.None),
        new(NutritionAiFeatureKeys.ClassifyYieldGroups, AiTask.ClassifyYieldGroups, AiExecutionMode.Sync, false, false, Small, true, AiCanaryKind.None),
    ];

    public static AiFeatureInfo? Find(string? key) =>
        key is null ? null : All.FirstOrDefault(feature => string.Equals(feature.Key, key, StringComparison.Ordinal));

    public static AiFeatureInfo Get(string key) =>
        Find(key) ?? throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown AI feature key.");

    /// <summary>The synchronous feature a task belongs to.</summary>
    public static AiFeatureInfo ForTask(AiTask task) =>
        All.FirstOrDefault(feature => feature.Task == task)
        ?? throw new ArgumentOutOfRangeException(nameof(task), task, "The task has no feature.");

    /// <summary>The batch feature that serves a task's requests when they are sent through the batch API.</summary>
    public static string BatchFeatureForTask(AiTask task) =>
        task switch
        {
            AiTask.DraftShopHints or AiTask.DraftProductAllergens or AiTask.MatchProductNutrition
                or AiTask.ClassifyDishTypes or AiTask.ClassifyYieldGroups => AiFeatureKeys.BulkShopHints,
            AiTask.VerifyRecipeServings => NutritionAiFeatureKeys.BulkVerifyServings,
            _ => AiFeatureKeys.BulkTranslate,
        };
}
