namespace FridgeFork.Application.Translation.Wire;

// The JSON documents exchanged with the model. "Input" payloads form the user turn; "Output" payloads are what
// the response schema allows back. Property names are camelCase on the wire (AiJson.Options). They must match the
// names in AiResponseSchemas exactly. Empty strings stand in for "none" (never null), so every output property
// is required and non-nullable.

/// <summary>User turn for <see cref="Ai.AiTask.TranslateRecipes"/>.</summary>
public sealed record RecipeTranslationInputPayload(
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyList<RecipeTextPayload> Recipes);

/// <summary>Answer for <see cref="Ai.AiTask.TranslateRecipes"/>.</summary>
public sealed record RecipeTranslationOutputPayload(IReadOnlyList<RecipeTextPayload> Recipes);

/// <summary>One recipe's text, used in both directions. An empty <c>Description</c> means none.</summary>
public sealed record RecipeTextPayload(
    string Key,
    string Title,
    string Description,
    IReadOnlyList<string> Ingredients,
    IReadOnlyList<string> Steps);

/// <summary>
/// User turn for <see cref="Ai.AiTask.TranslateUserRecipe"/>: one user-written recipe. <c>UiLanguage</c> is only a hint
/// (the app language the author typed in); the model detects the real language. An empty <c>Description</c> means none.
/// </summary>
public sealed record UserRecipeInputPayload(
    string UiLanguage,
    string Title,
    string Description,
    IReadOnlyList<UserRecipeNoteInputPayload> IngredientNotes,
    IReadOnlyList<string> Steps);

/// <summary>An ingredient note to translate. <c>Ingredient</c> is the product name, sent as context only (never translated).</summary>
public sealed record UserRecipeNoteInputPayload(string Ingredient, string Note);

/// <summary>
/// Answer for <see cref="Ai.AiTask.TranslateUserRecipe"/>. <c>DetectedLanguage</c> is a two-letter lowercase ISO 639-1 code.
/// <c>Translations</c> holds one entry per supported language other than the detected one, or is empty when the
/// detected language is not bg, en or fi.
/// </summary>
public sealed record UserRecipeOutputPayload(string DetectedLanguage, IReadOnlyList<UserRecipeLanguagePayload> Translations);

/// <summary>One language of a user-recipe answer. <c>IngredientNotes</c> are the translated notes, in the order they were sent.</summary>
public sealed record UserRecipeLanguagePayload(
    string Language,
    string Title,
    string Description,
    IReadOnlyList<string> IngredientNotes,
    IReadOnlyList<string> Steps);

/// <summary>User turn for <see cref="Ai.AiTask.TranslateProducts"/>.</summary>
public sealed record ProductTranslationInputPayload(
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyList<ProductTextPayload> Products);

/// <summary>Answer for <see cref="Ai.AiTask.TranslateProducts"/>.</summary>
public sealed record ProductTranslationOutputPayload(IReadOnlyList<ProductTextPayload> Products);

/// <summary>One product name with synonyms, used in both directions.</summary>
public sealed record ProductTextPayload(string Key, string Name, IReadOnlyList<string> Synonyms);

/// <summary>User turn for <see cref="Ai.AiTask.ClassifyRecipes"/>. An empty <c>SourceCategory</c> means none.</summary>
public sealed record RecipeClassificationInputPayload(IReadOnlyList<RecipeClassificationItemPayload> Recipes);

public sealed record RecipeClassificationItemPayload(
    string Key,
    string Title,
    string Description,
    IReadOnlyList<string> Ingredients,
    int StepCount,
    int? Minutes,
    string SourceCategory);

/// <summary>Answer for <see cref="Ai.AiTask.ClassifyRecipes"/>.</summary>
public sealed record RecipeClassificationOutputPayload(IReadOnlyList<RecipeClassificationResultPayload> Recipes);

public sealed record RecipeClassificationResultPayload(string Key, string Course, string Cuisine, string Difficulty);

/// <summary>User turn for <see cref="Ai.AiTask.ClassifyProducts"/>.</summary>
public sealed record ProductClassificationInputPayload(IReadOnlyList<ProductClassificationItemPayload> Products);

public sealed record ProductClassificationItemPayload(string Key, string Name);

/// <summary>Answer for <see cref="Ai.AiTask.ClassifyProducts"/>.</summary>
public sealed record ProductClassificationOutputPayload(IReadOnlyList<ProductClassificationResultPayload> Products);

public sealed record ProductClassificationResultPayload(string Key, string Category, bool IsPantryStaple);

/// <summary>Answer for <see cref="Ai.AiTask.ClassifyProductDiets"/> (its input reuses <see cref="ProductClassificationInputPayload"/>).</summary>
public sealed record ProductDietOutputPayload(IReadOnlyList<ProductDietResultPayload> Products);

public sealed record ProductDietResultPayload(string Key, IReadOnlyList<string> Traits);

/// <summary>User turn for <see cref="Ai.AiTask.ClassifyRecipeDiets"/>. An empty <c>Cuisine</c> means none.</summary>
public sealed record RecipeDietInputPayload(IReadOnlyList<RecipeDietItemPayload> Recipes);

public sealed record RecipeDietItemPayload(string Key, string Title, IReadOnlyList<string> Ingredients, string Cuisine);

/// <summary>Answer for <see cref="Ai.AiTask.ClassifyRecipeDiets"/>.</summary>
public sealed record RecipeDietOutputPayload(IReadOnlyList<RecipeDietResultPayload> Recipes);

public sealed record RecipeDietResultPayload(string Key, bool IsMediterranean);
