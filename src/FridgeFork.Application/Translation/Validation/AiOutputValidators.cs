using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Checks a parsed translation answer against the batch that was sent. An entry is accepted only when all of
/// these hold:
/// <list type="bullet">
/// <item>its key was sent and appears exactly once in the answer;</item>
/// <item>title, ingredients and steps are non-empty plain text within the output limits;</item>
/// <item>the description is empty exactly when the source had none;</item>
/// <item>it has as many ingredients and steps as the source;</item>
/// <item>no field exceeds 3 x its source length + 40 characters, which catches injected or invented content.</item>
/// </list>
/// Accepted text is trimmed. Keys in the answer that were never sent are ignored.
/// </summary>
public static class TranslationOutputValidator
{
    public static AiBatchResult<TranslatedRecipe> ValidateRecipes(
        IReadOnlyList<RecipeTranslationSource> sources,
        RecipeTranslationOutputPayload output,
        TranslationLanguage target)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<TranslatedRecipe>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Recipes, o => o.Key, target, failures))
        {
            var error = CheckRecipe(source.Text, item, out var text);
            if (error is null)
            {
                accepted.Add(new TranslatedRecipe(source.Key, target, text!));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, target, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<TranslatedRecipe>(accepted, failures, AiUsage.Zero);
    }

    /// <summary>Checks one translated recipe. Returns an error message, or null and the trimmed text.</summary>
    public static string? CheckRecipe(RecipeText source, RecipeTextPayload output, out RecipeText? translated)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        translated = null;

        var error = CheckField(source.Title, output.Title, "title", TranslationLimits.MaxOutputTitleLength, multiline: false)
            ?? CheckField(source.Description ?? string.Empty, output.Description, "description", TranslationLimits.MaxOutputDescriptionLength, multiline: true)
            ?? CheckList(source.IngredientNames, output.Ingredients, "ingredients", TranslationLimits.MaxOutputIngredientNameLength, multiline: false)
            ?? CheckList(source.Steps, output.Steps, "steps", TranslationLimits.MaxOutputStepLength, multiline: true);
        if (error is not null)
        {
            return error;
        }

        var description = output.Description.Trim();
        translated = new RecipeText(
            output.Title.Trim(),
            description.Length == 0 ? null : description,
            output.Ingredients.Select(name => name.Trim()).ToArray(),
            output.Steps.Select(step => step.Trim()).ToArray());
        return null;
    }

    public static AiBatchResult<TranslatedProduct> ValidateProducts(
        IReadOnlyList<ProductTranslationSource> sources,
        ProductTranslationOutputPayload output,
        TranslationLanguage target)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<TranslatedProduct>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Products, o => o.Key, target, failures))
        {
            var error = CheckProduct(source, item, out var name, out var synonyms);
            if (error is null)
            {
                accepted.Add(new TranslatedProduct(source.Key, target, name!, synonyms!));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, target, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<TranslatedProduct>(accepted, failures, AiUsage.Zero);
    }

    /// <summary>
    /// Checks one translated product. Synonyms are not 1:1 with the source: there may be up to 10, each a short
    /// single line. They are deduplicated (case-insensitive) and never equal to the name.
    /// </summary>
    public static string? CheckProduct(
        ProductTranslationSource source,
        ProductTextPayload output,
        out string? name,
        out IReadOnlyList<string>? synonyms)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        name = null;
        synonyms = null;

        var error = CheckField(source.Name, output.Name, "name", TranslationLimits.MaxOutputProductNameLength, multiline: false);
        if (error is not null)
        {
            return error;
        }

        if (output.Synonyms is null)
        {
            return "synonyms is missing.";
        }

        if (output.Synonyms.Count > TranslationLimits.MaxSynonyms)
        {
            return $"synonyms has more than {TranslationLimits.MaxSynonyms} items.";
        }

        for (var i = 0; i < output.Synonyms.Count; i++)
        {
            error = PlainTextRules.Check(output.Synonyms[i], $"synonyms[{i}]", TranslationLimits.MaxOutputProductNameLength, allowEmpty: false, allowNewLines: false);
            if (error is not null)
            {
                return error;
            }
        }

        var trimmedName = output.Name.Trim();
        name = trimmedName;
        synonyms = output.Synonyms
            .Select(synonym => synonym.Trim())
            .Where(synonym => !string.Equals(synonym, trimmedName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return null;
    }

    /// <summary>
    /// One translated field. The output must be empty exactly when the source is empty. Otherwise it must be
    /// plain text within <paramref name="maxLength"/> and within the expansion limit.
    /// </summary>
    public static string? CheckField(string? source, string? output, string field, int maxLength, bool multiline)
    {
        if (output is null)
        {
            return $"{field} is missing.";
        }

        var sourceLength = source?.Trim().Length ?? 0;
        if (sourceLength == 0)
        {
            return string.IsNullOrWhiteSpace(output) ? null : $"{field} must be empty because the source is empty.";
        }

        var error = PlainTextRules.Check(output, field, maxLength, allowEmpty: false, allowNewLines: multiline);
        if (error is not null)
        {
            return error;
        }

        var limit = (sourceLength * TranslationLimits.MaxExpansionFactor) + TranslationLimits.ExpansionSlack;
        return output.Trim().Length > limit
            ? $"{field} is more than {TranslationLimits.MaxExpansionFactor} times longer than its source."
            : null;
    }

    private static string? CheckList(IReadOnlyList<string> source, IReadOnlyList<string>? output, string field, int maxLength, bool multiline)
    {
        if (output is null)
        {
            return $"{field} is missing.";
        }

        if (output.Count != source.Count)
        {
            return $"{field} has {output.Count} items; the source has {source.Count}.";
        }

        for (var i = 0; i < output.Count; i++)
        {
            var error = CheckField(source[i], output[i], $"{field}[{i}]", maxLength, multiline);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }
}

/// <summary>
/// Checks a parsed classification answer. Every value must be one of the codes in
/// <see cref="ClassificationVocabulary"/>, compared ordinally.
/// </summary>
public static class ClassificationOutputValidator
{
    public static AiBatchResult<RecipeClassification> ValidateRecipes(
        IReadOnlyList<RecipeClassificationInput> sources,
        RecipeClassificationOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeClassification>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Recipes, o => o.Key, language: null, failures))
        {
            var error = CheckCode(item.Course, "course", ClassificationVocabulary.Course.All)
                ?? CheckCode(item.Cuisine, "cuisine", ClassificationVocabulary.Cuisine.All)
                ?? CheckCode(item.Difficulty, "difficulty", ClassificationVocabulary.Difficulty.All);
            if (error is null)
            {
                accepted.Add(new RecipeClassification(source.Key, item.Course, item.Cuisine, item.Difficulty));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, null, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<RecipeClassification>(accepted, failures, AiUsage.Zero);
    }

    public static AiBatchResult<ProductClassification> ValidateProducts(
        IReadOnlyList<ProductClassificationInput> sources,
        ProductClassificationOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ProductClassification>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Products, o => o.Key, language: null, failures))
        {
            var error = CheckCode(item.Category, "category", ClassificationVocabulary.ProductCategory.All);
            if (error is null)
            {
                accepted.Add(new ProductClassification(source.Key, item.Category, item.IsPantryStaple));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, null, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<ProductClassification>(accepted, failures, AiUsage.Zero);
    }

    /// <summary>
    /// Checks product diet traits. Every code must be in <see cref="ClassificationVocabulary.DietTrait"/>: an unknown code
    /// rejects the item (it is retried), nothing is guessed. Duplicates are merged, and Lactose implies Dairy (the stricter
    /// answer), so Dairy is added when only Lactose came back. Traits are returned in vocabulary order.
    /// </summary>
    public static AiBatchResult<ProductDietClassification> ValidateProductDiets(
        IReadOnlyList<ProductClassificationInput> sources,
        ProductDietOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ProductDietClassification>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Products, o => o.Key, language: null, failures))
        {
            var error = CheckTraits(item.Traits, out var traits);
            if (error is null)
            {
                accepted.Add(new ProductDietClassification(source.Key, traits!));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, null, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<ProductDietClassification>(accepted, failures, AiUsage.Zero);
    }

    public static AiBatchResult<RecipeDietClassification> ValidateRecipeDiets(
        IReadOnlyList<RecipeDietInput> sources,
        RecipeDietOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeDietClassification>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Recipes, o => o.Key, language: null, failures))
        {
            accepted.Add(new RecipeDietClassification(source.Key, item.IsMediterranean));
        }

        return new AiBatchResult<RecipeDietClassification>(accepted, failures, AiUsage.Zero);
    }

    private static string? CheckTraits(IReadOnlyList<string>? traits, out IReadOnlyList<string>? normalized)
    {
        normalized = null;
        if (traits is null)
        {
            return "traits is missing.";
        }

        if (traits.Count > ClassificationVocabulary.DietTrait.All.Count)
        {
            return $"traits has more than {ClassificationVocabulary.DietTrait.All.Count} items.";
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var trait in traits)
        {
            var error = CheckCode(trait, "trait", ClassificationVocabulary.DietTrait.All);
            if (error is not null)
            {
                return error;
            }

            set.Add(trait);
        }

        if (set.Contains(ClassificationVocabulary.DietTrait.Lactose))
        {
            set.Add(ClassificationVocabulary.DietTrait.Dairy);
        }

        normalized = ClassificationVocabulary.DietTrait.All.Where(set.Contains).ToArray();
        return null;
    }

    private static string? CheckCode(string? value, string field, IReadOnlyList<string> allowed) =>
        value is not null && allowed.Contains(value, StringComparer.Ordinal)
            ? null
            : $"{field} '{Shorten(value)}' is not one of: {string.Join(", ", allowed)}.";

    private static string Shorten(string? value) =>
        value is null ? "null" : value.Length <= 40 ? value : string.Concat(value.AsSpan(0, 40), "...");
}

/// <summary>Pairs each source item with its answer entry by key, and records missing and duplicate entries.</summary>
internal static class AiOutputMatcher
{
    public static List<(TSource Source, TOutput Output)> Pair<TSource, TOutput>(
        IReadOnlyList<TSource> sources,
        Func<TSource, string> sourceKey,
        IReadOnlyList<TOutput>? outputs,
        Func<TOutput, string?> outputKey,
        TranslationLanguage? language,
        List<AiItemFailure> failures)
        where TOutput : class
    {
        var byKey = new Dictionary<string, TOutput>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in outputs ?? Array.Empty<TOutput>())
        {
            if (output is null || outputKey(output) is not { } key)
            {
                continue;
            }

            if (!byKey.TryAdd(key, output))
            {
                duplicates.Add(key);
            }
        }

        var pairs = new List<(TSource, TOutput)>(sources.Count);
        foreach (var source in sources)
        {
            var key = sourceKey(source);
            if (duplicates.Contains(key))
            {
                failures.Add(new AiItemFailure(key, language, AiFailureReason.DuplicateInOutput, "The answer has more than one entry for this key."));
            }
            else if (byKey.TryGetValue(key, out var output))
            {
                pairs.Add((source, output));
            }
            else
            {
                failures.Add(new AiItemFailure(key, language, AiFailureReason.MissingFromOutput, "The answer has no entry for this key."));
            }
        }

        return pairs;
    }
}
