namespace FridgeFork.Application.Translation;

/// <summary>
/// Size limits for translation. Input limits are checked before anything is sent (cost protection). Output limits
/// are checked on every model answer. They are 1.5 times the input limits, because Finnish runs longer than Bulgarian.
/// On top of that, an output field may not exceed <c>3 x source length + 40</c> characters.
/// </summary>
public static class TranslationLimits
{
    /// <summary>The target lower bound for a batch. <see cref="AiBatchPlanner"/> aims for it; the service accepts fewer.</summary>
    public const int MinBatchRecipes = 20;

    public const int MaxBatchRecipes = 50;

    /// <summary>Source characters per batch. This keeps one target-language answer well under the output-token limit.</summary>
    public const int MaxBatchSourceCharacters = 40_000;

    public const int MaxKeyLength = 64;

    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 2_000;
    public const int MaxIngredients = 60;
    public const int MaxIngredientNameLength = 120;
    public const int MaxSteps = 40;
    public const int MaxStepLength = 1_500;
    public const int MaxRecipeSourceCharacters = 12_000;

    /// <summary>The longest ingredient note on a user recipe (the stored limit). Longer than an ingredient name, so it has its own limits.</summary>
    public const int MaxIngredientNoteLength = 400;

    public const int MaxOutputIngredientNoteLength = MaxIngredientNoteLength * 3 / 2;

    /// <summary>The longest language code a user-recipe answer may name as the detected language (ISO 639-1: exactly 2 letters).</summary>
    public const int DetectedLanguageLength = 2;

    public const int MaxBatchProducts = 200;
    public const int MaxProductNameLength = 120;
    public const int MaxSynonyms = 10;

    public const int MaxOutputTitleLength = MaxTitleLength * 3 / 2;
    public const int MaxOutputDescriptionLength = MaxDescriptionLength * 3 / 2;
    public const int MaxOutputIngredientNameLength = MaxIngredientNameLength * 3 / 2;
    public const int MaxOutputStepLength = MaxStepLength * 3 / 2;
    public const int MaxOutputProductNameLength = MaxProductNameLength * 3 / 2;

    /// <summary>An output field may be at most this many times longer than its source (plus <see cref="ExpansionSlack"/>).</summary>
    public const int MaxExpansionFactor = 3;

    public const int ExpansionSlack = 40;
}

/// <summary>Size limits for classification.</summary>
public static class ClassificationLimits
{
    public const int MaxBatchRecipes = 50;
    public const int MaxBatchProducts = 200;

    /// <summary>Only this much of a recipe description is sent: the title and ingredients carry the signal.</summary>
    public const int MaxDescriptionCharactersSent = 300;

    public const int MaxSourceCategoryLength = 120;

    /// <summary>The longest cuisine hint sent with a recipe diet request (the stored cuisine is at most 40 characters).</summary>
    public const int MaxCuisineLength = 40;
    public const int MaxStepCount = 500;
    public const int MaxMinutes = 10_000;
}
