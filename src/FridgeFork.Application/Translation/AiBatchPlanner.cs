namespace FridgeFork.Application.Translation;

/// <summary>
/// Cuts a large list (the whole catalogue) into batches for the AI ports. The importer persists after every batch,
/// so a run can resume. Rules, in priority order:
/// <list type="number">
/// <item>Input order is kept and every item lands in exactly one batch.</item>
/// <item>A batch never holds more than <c>maxBatchSize</c> items.</item>
/// <item>A batch's items never add up to more than <c>maxBatchCharacters</c>. An item that is bigger on its own
/// gets its own batch (the service will then reject it as InputRejected).</item>
/// <item>Batches are balanced: 101 recipes become 34 + 34 + 33, not 50 + 50 + 1. So with 20 or more items and no
/// character pressure, every batch holds at least 20.</item>
/// </list>
/// </summary>
public static class AiBatchPlanner
{
    /// <summary>Batches for <see cref="ITranslationService.TranslateRecipesAsync"/> (20-50 recipes, at most 40,000 source characters).</summary>
    public static IReadOnlyList<IReadOnlyList<RecipeTranslationSource>> PlanRecipeTranslation(
        IReadOnlyList<RecipeTranslationSource> recipes,
        int maxBatchSize = TranslationLimits.MaxBatchRecipes,
        int maxBatchCharacters = TranslationLimits.MaxBatchSourceCharacters) =>
        Plan(recipes, maxBatchSize, recipe => recipe.Text?.CharacterCount ?? 0, maxBatchCharacters);

    /// <summary>Batches for <see cref="IRecipeRewriter.RewriteRecipesAsync"/> (20-50 recipes, at most 40,000 source characters).</summary>
    public static IReadOnlyList<IReadOnlyList<RecipeRewriteSource>> PlanRecipeRewrite(
        IReadOnlyList<RecipeRewriteSource> recipes,
        int maxBatchSize = RewriteLimits.MaxBatchRecipes,
        int maxBatchCharacters = RewriteLimits.MaxBatchSourceCharacters) =>
        Plan(recipes, maxBatchSize, RecipeRewriter.CharacterCount, maxBatchCharacters);

    /// <summary>Batches for <see cref="ITranslationService.TranslateProductsAsync"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<ProductTranslationSource>> PlanProductTranslation(
        IReadOnlyList<ProductTranslationSource> products,
        int maxBatchSize = TranslationLimits.MaxBatchProducts) =>
        Plan(products, maxBatchSize);

    /// <summary>Batches for <see cref="ICatalogueClassifier.ClassifyRecipesAsync"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<RecipeClassificationInput>> PlanRecipeClassification(
        IReadOnlyList<RecipeClassificationInput> recipes,
        int maxBatchSize = ClassificationLimits.MaxBatchRecipes) =>
        Plan(recipes, maxBatchSize);

    /// <summary>Batches for <see cref="ICatalogueClassifier.ClassifyProductsAsync"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<ProductClassificationInput>> PlanProductClassification(
        IReadOnlyList<ProductClassificationInput> products,
        int maxBatchSize = ClassificationLimits.MaxBatchProducts) =>
        Plan(products, maxBatchSize);

    /// <summary>The general algorithm. Without <paramref name="sizeOf"/>, only the item count matters.</summary>
    public static IReadOnlyList<IReadOnlyList<T>> Plan<T>(
        IReadOnlyList<T> items,
        int maxBatchSize,
        Func<T, int>? sizeOf = null,
        int maxBatchCharacters = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchCharacters, 1);

        if (items.Count == 0)
        {
            return [];
        }

        var batchCount = (items.Count + maxBatchSize - 1) / maxBatchSize;
        var targetSize = (items.Count + batchCount - 1) / batchCount;

        var batches = new List<IReadOnlyList<T>>(batchCount);
        var current = new List<T>(targetSize);
        long currentCharacters = 0;

        foreach (var item in items)
        {
            var size = Math.Max(0, sizeOf?.Invoke(item) ?? 0);
            if (current.Count > 0 && (current.Count >= targetSize || currentCharacters + size > maxBatchCharacters))
            {
                batches.Add(current);
                current = new List<T>(targetSize);
                currentCharacters = 0;
            }

            current.Add(item);
            currentCharacters += size;
        }

        batches.Add(current);
        return batches;
    }
}
