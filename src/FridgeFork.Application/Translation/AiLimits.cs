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

/// <summary>
/// Limits and thresholds for <see cref="IRecipeRewriter"/>. Input limits are the translation limits. The similarity
/// thresholds are a first guess: tune them on the first real sample (see the importer's rewrite dry run).
/// </summary>
public static class RewriteLimits
{
    public const int MaxBatchRecipes = TranslationLimits.MaxBatchRecipes;

    /// <summary>Source characters per batch (title, description, ingredients and steps), so one answer stays under the output-token limit.</summary>
    public const int MaxBatchSourceCharacters = TranslationLimits.MaxBatchSourceCharacters;

    /// <summary>A rewritten field may be at most this many times longer than its source (plus <see cref="ExpansionSlack"/>).</summary>
    public const int MaxExpansionFactor = 2;

    public const int ExpansionSlack = 40;

    /// <summary>A rewritten field of a source longer than <see cref="ShrinkCheckMinSourceLength"/> may not be shorter than source length / this (catches dropped content).</summary>
    public const int MaxShrinkFactor = 3;

    public const int ShrinkCheckMinSourceLength = 60;

    /// <summary>Overlap is measured on word n-grams of this size (lower-cased, punctuation ignored).</summary>
    public const int ShingleSize = 3;

    /// <summary>Texts with fewer words than this are not overlap-checked on their own (too few n-grams to mean anything).</summary>
    public const int MinWordsForOverlapCheck = 6;

    /// <summary>
    /// A step or description is rejected when this share of its word 3-grams also occurs in the source text of the
    /// same field. 0.6 allows shared stock phrases and quantities but rejects a light paraphrase.
    /// </summary>
    public const double MaxFieldOverlap = 0.6;

    /// <summary>The same measure over description plus all steps together. Stricter, because it averages out stock phrases.</summary>
    public const double MaxRecipeOverlap = 0.4;
}

/// <summary>Size limits for classification.</summary>
public static class ClassificationLimits
{
    public const int MaxBatchRecipes = 50;
    public const int MaxBatchProducts = 200;

    /// <summary>Only this much of a recipe description is sent: the title and ingredients carry the signal.</summary>
    public const int MaxDescriptionCharactersSent = 300;

    public const int MaxSourceCategoryLength = 120;
    public const int MaxStepCount = 500;
    public const int MaxMinutes = 10_000;
}
