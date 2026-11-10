using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Application.Translation.Wire;

/// <summary>
/// Response schemas for each task. Property names mirror the output payload records (camelCase). Each array of
/// results must hold exactly as many entries as were sent.
/// </summary>
public static class AiResponseSchemas
{
    private static AiSchema Key { get; } = AiSchema.Text(TranslationLimits.MaxKeyLength, minLength: 1);

    public static AiSchema RecipeTranslation(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "recipes",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("title", AiSchema.Text(TranslationLimits.MaxOutputTitleLength, minLength: 1)),
                    new AiSchemaProperty("description", AiSchema.Text(TranslationLimits.MaxOutputDescriptionLength)),
                    new AiSchemaProperty(
                        "ingredients",
                        AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputIngredientNameLength, minLength: 1), TranslationLimits.MaxIngredients)),
                    new AiSchemaProperty(
                        "steps",
                        AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputStepLength, minLength: 1), TranslationLimits.MaxSteps))),
                maxItems: recipeCount,
                minItems: recipeCount)));

    /// <summary>
    /// The user-recipe answer: a two-letter language code, and 0-2 translations (one per supported language other than the
    /// detected one). Each translation must have exactly <paramref name="noteCount"/> notes and <paramref name="stepCount"/>
    /// steps, so a short or empty list fails the schema check and takes the one-shot model fallback (the validator still checks it).
    /// </summary>
    public static AiSchema UserRecipeTranslation(int noteCount, int stepCount) =>
        AiSchema.ObjectOf(
            new AiSchemaProperty("detectedLanguage", AiSchema.Text(TranslationLimits.DetectedLanguageLength, minLength: TranslationLimits.DetectedLanguageLength)),
            new AiSchemaProperty(
                "translations",
                AiSchema.ListOf(
                    AiSchema.ObjectOf(
                        new AiSchemaProperty("language", AiSchema.OneOf(TranslationLanguages.All.Select(language => language.ToIsoCode()).ToArray())),
                        new AiSchemaProperty("title", AiSchema.Text(TranslationLimits.MaxOutputTitleLength, minLength: 1)),
                        new AiSchemaProperty("description", AiSchema.Text(TranslationLimits.MaxOutputDescriptionLength)),
                        new AiSchemaProperty(
                            "ingredientNotes",
                            AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputIngredientNoteLength, minLength: 1), noteCount, minItems: noteCount)),
                        new AiSchemaProperty(
                            "steps",
                            AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputStepLength, minLength: 1), stepCount, minItems: stepCount))),
                    maxItems: TranslationLanguages.All.Count - 1)));

    public static AiSchema ProductTranslation(int productCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "products",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("name", AiSchema.Text(TranslationLimits.MaxOutputProductNameLength, minLength: 1)),
                    new AiSchemaProperty(
                        "synonyms",
                        AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputProductNameLength, minLength: 1), TranslationLimits.MaxSynonyms))),
                maxItems: productCount,
                minItems: productCount)));

    public static AiSchema RecipeClassification(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "recipes",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("course", AiSchema.OneOf(ClassificationVocabulary.Course.All)),
                    new AiSchemaProperty("cuisine", AiSchema.OneOf(ClassificationVocabulary.Cuisine.All)),
                    new AiSchemaProperty("difficulty", AiSchema.OneOf(ClassificationVocabulary.Difficulty.All))),
                maxItems: recipeCount,
                minItems: recipeCount)));

    public static AiSchema ProductClassification(int productCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "products",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("category", AiSchema.OneOf(ClassificationVocabulary.ProductCategory.All)),
                    new AiSchemaProperty("isPantryStaple", AiSchema.Flag())),
                maxItems: productCount,
                minItems: productCount)));

    public static AiSchema ProductDiets(int productCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "products",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty(
                        "traits",
                        AiSchema.ListOf(AiSchema.OneOf(ClassificationVocabulary.DietTrait.All), ClassificationVocabulary.DietTrait.All.Count))),
                maxItems: productCount,
                minItems: productCount)));

    /// <summary>
    /// The photo-pick answer: <c>{ picks: [{ recipeRef, slug }] }</c>. A pick with an empty <c>slug</c> means "none fits"
    /// (the schema subset has no nullable type; empty stands for none, as in the other tasks). At most one pick per recipe
    /// sent; fewer is allowed, because the caller treats a recipe with no pick as undecided.
    /// </summary>
    public static AiSchema RecipePhotoPicks(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "picks",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("recipeRef", Key),
                    new AiSchemaProperty("slug", AiSchema.Text(PhotoPickLimits.MaxSlugLength))),
                maxItems: recipeCount)));

    /// <summary>
    /// The structuring answer: one entry per recipe sent, each with its classification, time, servings and one ingredient row
    /// per input line. The row count per recipe differs, so the schema bounds it only by the maximum; the validator checks the
    /// exact count. 0 stands for "no amount" and an empty string for "no note" (the schema subset has no nullable type).
    /// </summary>
    public static AiSchema RecipeStructure(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "recipes",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("course", AiSchema.OneOf(ClassificationVocabulary.Course.All)),
                    new AiSchemaProperty("cuisine", AiSchema.OneOf(ClassificationVocabulary.Cuisine.All)),
                    new AiSchemaProperty("difficulty", AiSchema.OneOf(ClassificationVocabulary.Difficulty.All)),
                    new AiSchemaProperty("totalMinutes", AiSchema.Whole()),
                    new AiSchemaProperty("baseServings", AiSchema.Whole()),
                    new AiSchemaProperty(
                        "ingredients",
                        AiSchema.ListOf(
                            AiSchema.ObjectOf(
                                new AiSchemaProperty("product", AiSchema.Text(RecipeStructuringLimits.MaxProductLength)),
                                new AiSchemaProperty("amount", AiSchema.Decimal()),
                                new AiSchemaProperty("amountMax", AiSchema.Decimal()),
                                new AiSchemaProperty("unit", AiSchema.OneOf(StructuringVocabulary.UnitCodes)),
                                new AiSchemaProperty("optional", AiSchema.Flag()),
                                new AiSchemaProperty("note", AiSchema.Text(RecipeStructuringLimits.MaxNoteLength)),
                                new AiSchemaProperty("skip", AiSchema.Flag())),
                            RecipeStructuringLimits.MaxIngredientLines))),
                maxItems: recipeCount,
                minItems: recipeCount)));

    public static AiSchema RecipeDiets(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "recipes",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", Key),
                    new AiSchemaProperty("isMediterranean", AiSchema.Flag())),
                maxItems: recipeCount,
                minItems: recipeCount)));
}
