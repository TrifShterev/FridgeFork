using System.Text.RegularExpressions;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Per-item input rules. An item that breaks one is never sent: it comes back as
/// <see cref="AiFailureReason.InputRejected"/>, and the rest of the batch goes ahead. Apply the <c>Normalize</c>
/// methods first: the services do.
/// </summary>
public static partial class AiInputRules
{
    /// <summary>A valid correlation key: 1-64 characters of <c>A-Z a-z 0-9 _ . : -</c>.</summary>
    public static bool IsValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>True when every key is valid and no two are equal (ordinal comparison).</summary>
    public static bool AreValidUniqueKeys(IEnumerable<string?> keys)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!IsValidKey(key) || !seen.Add(key!))
            {
                return false;
            }
        }

        return true;
    }

    public static RecipeText Normalize(RecipeText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var description = PlainTextRules.NormalizeBlock(text.Description);
        return new RecipeText(
            PlainTextRules.NormalizeLine(text.Title),
            description.Length == 0 ? null : description,
            text.IngredientNames?.Select(PlainTextRules.NormalizeLine).ToArray() ?? [],
            text.Steps?.Select(PlainTextRules.NormalizeBlock).ToArray() ?? []);
    }

    public static ProductTranslationSource Normalize(ProductTranslationSource product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product with
        {
            Name = PlainTextRules.NormalizeLine(product.Name),
            Synonyms = product.Synonyms?
                .Select(PlainTextRules.NormalizeLine)
                .Where(synonym => synonym.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? [],
        };
    }

    public static RecipeClassificationInput Normalize(RecipeClassificationInput recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var description = PlainTextRules.NormalizeLine(recipe.Description);
        var category = PlainTextRules.NormalizeLine(recipe.SourceCategory);
        return recipe with
        {
            Title = PlainTextRules.NormalizeLine(recipe.Title),
            Description = description.Length == 0 ? null : description,
            IngredientNames = recipe.IngredientNames?.Select(PlainTextRules.NormalizeLine).ToArray() ?? [],
            SourceCategory = category.Length == 0 ? null : category,
        };
    }

    public static ProductClassificationInput Normalize(ProductClassificationInput product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product with { Name = PlainTextRules.NormalizeLine(product.Name) };
    }

    public static RecipeDietInput Normalize(RecipeDietInput recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var cuisine = PlainTextRules.NormalizeLine(recipe.Cuisine);
        return recipe with
        {
            Title = PlainTextRules.NormalizeLine(recipe.Title),
            IngredientNames = recipe.IngredientNames?.Select(PlainTextRules.NormalizeLine).ToArray() ?? [],
            Cuisine = cuisine.Length == 0 ? null : cuisine,
        };
    }

    /// <summary>
    /// Normalises a recipe to structure: single-line title and ingredient lines, single-line steps. Empty steps are dropped
    /// (they carry no signal); empty ingredient lines are kept, because the answer is aligned with the input by index.
    /// </summary>
    public static RecipeStructureInput Normalize(RecipeStructureInput recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return recipe with
        {
            Title = PlainTextRules.NormalizeLine(recipe.Title),
            IngredientLines = recipe.IngredientLines?.Select(PlainTextRules.NormalizeLine).ToArray() ?? [],
            Steps = recipe.Steps?.Select(PlainTextRules.NormalizeLine).Where(step => step.Length > 0).ToArray() ?? [],
        };
    }

    /// <summary>
    /// Input rules for structuring: a title, 1-60 non-empty ingredient lines of at most 300 characters. An empty line is
    /// rejected (the importer should drop blank lines before it counts them). Steps are only context and never rejected.
    /// </summary>
    public static string? CheckRecipeForStructuring(RecipeStructureInput? recipe)
    {
        if (recipe is null)
        {
            return "The recipe is missing.";
        }

        var error = PlainTextRules.Check(recipe.Title, "title", TranslationLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false);
        if (error is not null)
        {
            return error;
        }

        if (recipe.IngredientLines.Count == 0)
        {
            return "ingredientLines is empty.";
        }

        return CheckList(recipe.IngredientLines, "ingredientLines", RecipeStructuringLimits.MaxIngredientLines, RecipeStructuringLimits.MaxIngredientLineLength, allowNewLines: false);
    }

    public static string? CheckRecipeForDiet(RecipeDietInput? recipe)
    {
        if (recipe is null)
        {
            return "The recipe is missing.";
        }

        return PlainTextRules.Check(recipe.Title, "title", TranslationLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(recipe.Cuisine ?? string.Empty, "cuisine", ClassificationLimits.MaxCuisineLength, allowEmpty: true, allowNewLines: false)
            ?? CheckList(recipe.IngredientNames, "ingredients", TranslationLimits.MaxIngredients, TranslationLimits.MaxIngredientNameLength, allowNewLines: false);
    }

    /// <summary>Checks one recipe's translatable text. Returns an error message, or null when the text is acceptable.</summary>
    public static string? CheckRecipe(RecipeText? text)
    {
        if (text is null)
        {
            return "The recipe text is missing.";
        }

        var error = PlainTextRules.Check(text.Title, "title", TranslationLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(text.Description ?? string.Empty, "description", TranslationLimits.MaxDescriptionLength, allowEmpty: true, allowNewLines: true)
            ?? CheckList(text.IngredientNames, "ingredients", TranslationLimits.MaxIngredients, TranslationLimits.MaxIngredientNameLength, allowNewLines: false)
            ?? CheckList(text.Steps, "steps", TranslationLimits.MaxSteps, TranslationLimits.MaxStepLength, allowNewLines: true);
        if (error is not null)
        {
            return error;
        }

        return text.CharacterCount > TranslationLimits.MaxRecipeSourceCharacters
            ? $"The recipe is longer than {TranslationLimits.MaxRecipeSourceCharacters} characters in total."
            : null;
    }

    public static string? CheckProduct(ProductTranslationSource? product)
    {
        if (product is null)
        {
            return "The product is missing.";
        }

        return PlainTextRules.Check(product.Name, "name", TranslationLimits.MaxProductNameLength, allowEmpty: false, allowNewLines: false)
            ?? CheckList(product.Synonyms, "synonyms", TranslationLimits.MaxSynonyms, TranslationLimits.MaxProductNameLength, allowNewLines: false);
    }

    public static string? CheckRecipeForClassification(RecipeClassificationInput? recipe)
    {
        if (recipe is null)
        {
            return "The recipe is missing.";
        }

        var error = PlainTextRules.Check(recipe.Title, "title", TranslationLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(recipe.Description ?? string.Empty, "description", TranslationLimits.MaxDescriptionLength, allowEmpty: true, allowNewLines: false)
            ?? PlainTextRules.Check(recipe.SourceCategory ?? string.Empty, "sourceCategory", ClassificationLimits.MaxSourceCategoryLength, allowEmpty: true, allowNewLines: false)
            ?? CheckList(recipe.IngredientNames, "ingredients", TranslationLimits.MaxIngredients, TranslationLimits.MaxIngredientNameLength, allowNewLines: false);
        if (error is not null)
        {
            return error;
        }

        if (recipe.StepCount is < 0 or > ClassificationLimits.MaxStepCount)
        {
            return $"stepCount must be between 0 and {ClassificationLimits.MaxStepCount}.";
        }

        return recipe.Minutes is < 1 or > ClassificationLimits.MaxMinutes
            ? $"minutes must be between 1 and {ClassificationLimits.MaxMinutes}."
            : null;
    }

    public static string? CheckProductForClassification(ProductClassificationInput? product) =>
        product is null
            ? "The product is missing."
            : PlainTextRules.Check(product.Name, "name", TranslationLimits.MaxProductNameLength, allowEmpty: false, allowNewLines: false);

    private static string? CheckList(IReadOnlyList<string>? items, string field, int maxCount, int maxLength, bool allowNewLines)
    {
        if (items is null)
        {
            return $"{field} is missing.";
        }

        if (items.Count > maxCount)
        {
            return $"{field} has more than {maxCount} items.";
        }

        for (var i = 0; i < items.Count; i++)
        {
            var error = PlainTextRules.Check(items[i], $"{field}[{i}]", maxLength, allowEmpty: false, allowNewLines);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}\\z")]
    private static partial Regex KeyPattern();
}
