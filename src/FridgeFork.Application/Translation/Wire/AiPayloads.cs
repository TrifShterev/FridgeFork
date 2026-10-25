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
