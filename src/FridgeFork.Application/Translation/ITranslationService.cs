namespace FridgeFork.Application.Translation;

/// <summary>
/// Machine translation of recipes and product names (port; implemented by <see cref="TranslationService"/> over
/// the AI client registered by <c>AddAi()</c>).
/// <list type="bullet">
/// <item>Catalogue: the importer sends BG batches of 20-50 recipes and stores the results as Draft.</item>
/// <item>Web and user recipes: one recipe at a time (<see cref="TranslationServiceExtensions.TranslateRecipeAsync"/>), stored as Machine.</item>
/// </list>
/// Batch-level mistakes (too many items, duplicate or malformed keys, bad languages) throw
/// <c>FluentValidation.ValidationException</c>. Item-level problems never throw: they come back as
/// <see cref="AiItemFailure"/>s. Provider failures (network, quota, budget) throw
/// <see cref="Ai.AiClientException"/>.
/// </summary>
public interface ITranslationService
{
    Task<AiBatchResult<TranslatedRecipe>> TranslateRecipesAsync(
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<AiBatchResult<TranslatedProduct>> TranslateProductsAsync(
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Suggests course, cuisine and difficulty for recipes, and category plus pantry-staple flag for products
/// (port; implemented by <see cref="CatalogueClassifier"/>). Batches: 1-50 recipes, 1-200 products. Error
/// behaviour is the same as <see cref="ITranslationService"/>.
/// </summary>
public interface ICatalogueClassifier
{
    Task<AiBatchResult<RecipeClassification>> ClassifyRecipesAsync(
        IReadOnlyList<RecipeClassificationInput> recipes,
        CancellationToken cancellationToken = default);

    Task<AiBatchResult<ProductClassification>> ClassifyProductsAsync(
        IReadOnlyList<ProductClassificationInput> products,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Suggests the diet traits (<see cref="ClassificationVocabulary.DietTrait"/> codes) of 1-200 products. A product
    /// with none of the traits comes back with an empty list. Same error behaviour as the other methods.
    /// </summary>
    Task<AiBatchResult<ProductDietClassification>> ClassifyProductDietsAsync(
        IReadOnlyList<ProductClassificationInput> products,
        CancellationToken cancellationToken = default);

    /// <summary>Suggests the Mediterranean flag of 1-50 recipes, judged from title and ingredients.</summary>
    Task<AiBatchResult<RecipeDietClassification>> ClassifyRecipeDietsAsync(
        IReadOnlyList<RecipeDietInput> recipes,
        CancellationToken cancellationToken = default);
}

/// <summary>Convenience paths on <see cref="ITranslationService"/>.</summary>
public static class TranslationServiceExtensions
{
    /// <summary>
    /// The single-recipe path for web and user recipes: translates one recipe from <paramref name="source"/> into
    /// the two other languages (one model call per language). Store the results as Machine.
    /// </summary>
    public static Task<AiBatchResult<TranslatedRecipe>> TranslateRecipeAsync(
        this ITranslationService service,
        RecipeTranslationSource recipe,
        TranslationLanguage source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(recipe);
        return service.TranslateRecipesAsync(
            new RecipeTranslationBatchRequest([recipe], source.OtherLanguages(), source),
            cancellationToken);
    }
}
