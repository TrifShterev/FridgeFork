namespace FridgeFork.Application.Translation;

/// <summary>
/// The translatable text of one recipe, in one language. Ingredient names and steps keep their order:
/// a translation has exactly as many of each as its source, so index i maps to the same ingredient row or step.
/// </summary>
/// <remarks><c>Description</c> is null when the recipe has none.</remarks>
public sealed record RecipeText(
    string Title,
    string? Description,
    IReadOnlyList<string> IngredientNames,
    IReadOnlyList<string> Steps)
{
    /// <summary>Total characters of all fields: the unit of the per-recipe and per-batch size budgets.</summary>
    public int CharacterCount =>
        (Title?.Length ?? 0)
        + (Description?.Length ?? 0)
        + (IngredientNames?.Sum(name => name?.Length ?? 0) ?? 0)
        + (Steps?.Sum(step => step?.Length ?? 0) ?? 0);
}

/// <summary>
/// A recipe to translate. <c>Key</c> is the caller's correlation id (for the catalogue: the source ExternalId),
/// 1-64 characters of <c>A-Z a-z 0-9 _ . : -</c>, unique within a batch.
/// </summary>
public sealed record RecipeTranslationSource(string Key, RecipeText Text);

/// <summary>
/// A batch of 1-50 recipes (20-50 is the target size, see <see cref="AiBatchPlanner"/>) in one source language,
/// translated to each target language. Each target is a separate model call.
/// </summary>
public sealed record RecipeTranslationBatchRequest(
    IReadOnlyList<RecipeTranslationSource> Recipes,
    IReadOnlyList<TranslationLanguage> Targets,
    TranslationLanguage Source = TranslationLanguage.Bg);

/// <summary>One recipe translated into one language. The importer stores it as Draft; web and user recipes as Machine.</summary>
public sealed record TranslatedRecipe(string Key, TranslationLanguage Language, RecipeText Text);

/// <summary>A product (ingredient) name and its search synonyms in the source language.</summary>
public sealed record ProductTranslationSource(string Key, string Name, IReadOnlyList<string> Synonyms);

/// <summary>A batch of 1-200 products in one source language, translated to each target language.</summary>
public sealed record ProductTranslationBatchRequest(
    IReadOnlyList<ProductTranslationSource> Products,
    IReadOnlyList<TranslationLanguage> Targets,
    TranslationLanguage Source = TranslationLanguage.Bg);

/// <summary>
/// A product name in one language, with 0-10 synonyms in that language. Synonyms are not a 1:1 translation of
/// the source synonyms: they are the names a cook would type in the target language (deduplicated, never equal to the name).
/// </summary>
public sealed record TranslatedProduct(string Key, TranslationLanguage Language, string Name, IReadOnlyList<string> Synonyms);
