using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentValidation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Checks a parsed rewrite answer against the batch that was sent. An entry is accepted only when all of these hold
/// (any failure is <see cref="AiFailureReason.InvalidOutput"/>, so the importer retries it):
/// <list type="bullet">
/// <item>its key was sent and appears exactly once;</item>
/// <item>title and steps are non-empty plain text within the output limits; the description is empty exactly when the source had none;</item>
/// <item>it has as many steps as the source;</item>
/// <item>no field is more than <see cref="RewriteLimits.MaxExpansionFactor"/> times longer, or (for sources over
/// <see cref="RewriteLimits.ShrinkCheckMinSourceLength"/> characters) more than <see cref="RewriteLimits.MaxShrinkFactor"/> times shorter, than its source;</item>
/// <item>every number of a source title, description or step (amounts, degrees, minutes) appears in the matching rewritten field;</item>
/// <item>each description or step of at least <see cref="RewriteLimits.MinWordsForOverlapCheck"/> words shares at most
/// <see cref="RewriteLimits.MaxFieldOverlap"/> of its word 3-grams with its source, and description plus steps together share at most
/// <see cref="RewriteLimits.MaxRecipeOverlap"/>.</item>
/// </list>
/// </summary>
public static partial class RewriteOutputValidator
{
    public static AiBatchResult<RewrittenRecipe> Validate(
        IReadOnlyList<RecipeRewriteSource> sources,
        RewriteOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RewrittenRecipe>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Recipes, o => o.Key, language: null, failures))
        {
            var error = Check(source, item, out var recipe);
            if (error is null)
            {
                accepted.Add(recipe!);
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, null, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<RewrittenRecipe>(accepted, failures, AiUsage.Zero);
    }

    /// <summary>Checks one rewritten recipe. Returns an error message, or null and the trimmed recipe. Error messages never quote text.</summary>
    public static string? Check(RecipeRewriteSource source, RewrittenRecipePayload output, out RewrittenRecipe? rewritten)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        rewritten = null;

        if (output.Steps is null)
        {
            return "steps is missing.";
        }

        if (output.Steps.Count != source.Steps.Count)
        {
            return $"steps has {output.Steps.Count} items; the source has {source.Steps.Count}.";
        }

        var error = CheckField(source.Title, output.Title, "title", TranslationLimits.MaxOutputTitleLength, multiline: false)
            ?? CheckField(source.Description, output.Description, "description", TranslationLimits.MaxOutputDescriptionLength, multiline: true);
        for (var i = 0; error is null && i < output.Steps.Count; i++)
        {
            error = CheckField(source.Steps[i], output.Steps[i], $"steps[{i}]", TranslationLimits.MaxOutputStepLength, multiline: true);
        }

        if (error is not null)
        {
            return error;
        }

        var hasDescription = !string.IsNullOrWhiteSpace(source.Description);
        var sourceBody = new StringBuilder();
        var outputBody = new StringBuilder();
        if (hasDescription)
        {
            sourceBody.Append(source.Description).Append(' ');
            outputBody.Append(output.Description).Append(' ');
            error = CheckOverlap(source.Description!, output.Description, "description");
        }

        for (var i = 0; error is null && i < output.Steps.Count; i++)
        {
            sourceBody.Append(source.Steps[i]).Append(' ');
            outputBody.Append(output.Steps[i]).Append(' ');
            error = CheckOverlap(source.Steps[i], output.Steps[i], $"steps[{i}]");
        }

        if (error is not null)
        {
            return error;
        }

        var overlap = TextOverlap.Containment(outputBody.ToString(), sourceBody.ToString(), RewriteLimits.MinWordsForOverlapCheck);
        if (overlap > RewriteLimits.MaxRecipeOverlap)
        {
            return $"The rewrite is too close to the source: {Percent(overlap)} of its word 3-grams occur in the source (limit {Percent(RewriteLimits.MaxRecipeOverlap)}).";
        }

        var description = output.Description.Trim();
        rewritten = new RewrittenRecipe(
            source.Key,
            output.Title.Trim(),
            description.Length == 0 ? null : description,
            output.Steps.Select(step => step.Trim()).ToArray());
        return null;
    }

    /// <summary>
    /// The numbers in <paramref name="text"/> as normalised tokens (digits with an optional decimal part; a decimal
    /// comma becomes a point). "180°C" gives "180", "1,5 ч.л." gives "1.5".
    /// </summary>
    public static IReadOnlySet<string> Numbers(string? text)
    {
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
        {
            return numbers;
        }

        foreach (Match match in NumberPattern().Matches(text))
        {
            numbers.Add(match.Value.Replace(',', '.'));
        }

        return numbers;
    }

    private static string? CheckField(string? source, string? output, string field, int maxLength, bool multiline)
    {
        if (output is null)
        {
            return $"{field} is missing.";
        }

        var sourceText = source?.Trim() ?? string.Empty;
        if (sourceText.Length == 0)
        {
            return string.IsNullOrWhiteSpace(output) ? null : $"{field} must be empty because the source is empty.";
        }

        var error = PlainTextRules.Check(output, field, maxLength, allowEmpty: false, allowNewLines: multiline);
        if (error is not null)
        {
            return error;
        }

        var outputLength = output.Trim().Length;
        if (outputLength > (sourceText.Length * RewriteLimits.MaxExpansionFactor) + RewriteLimits.ExpansionSlack)
        {
            return $"{field} is more than {RewriteLimits.MaxExpansionFactor} times longer than its source.";
        }

        if (sourceText.Length > RewriteLimits.ShrinkCheckMinSourceLength && outputLength * RewriteLimits.MaxShrinkFactor < sourceText.Length)
        {
            return $"{field} is more than {RewriteLimits.MaxShrinkFactor} times shorter than its source.";
        }

        var outputNumbers = Numbers(output);
        var missing = Numbers(sourceText).Where(number => !outputNumbers.Contains(number)).ToArray();
        return missing.Length > 0
            ? $"{field} lost number(s) of the source: {string.Join(", ", missing)}."
            : null;
    }

    private static string? CheckOverlap(string source, string output, string field)
    {
        var overlap = TextOverlap.Containment(output, source, RewriteLimits.MinWordsForOverlapCheck);
        return overlap > RewriteLimits.MaxFieldOverlap
            ? $"{field} is too close to the source: {Percent(overlap)} of its word 3-grams occur in the source (limit {Percent(RewriteLimits.MaxFieldOverlap)})."
            : null;
    }

    private static string Percent(double share) => (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    [GeneratedRegex("[0-9]+(?:[.,][0-9]+)?")]
    private static partial Regex NumberPattern();
}

/// <summary>Word n-gram overlap between two texts: the cheap "is this just the original?" check.</summary>
public static class TextOverlap
{
    /// <summary>Lower-cased words: runs of letters and digits.</summary>
    public static IReadOnlyList<string> Words(string? text)
    {
        var words = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return words;
        }

        var current = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(char.ToLowerInvariant(c));
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    /// <summary>
    /// The share of <paramref name="output"/>'s word 3-grams that also occur in <paramref name="source"/>, from 0 to 1.
    /// Returns 0 when <paramref name="output"/> has fewer than <paramref name="minWords"/> words.
    /// </summary>
    public static double Containment(string? output, string? source, int minWords)
    {
        var outputWords = Words(output);
        if (outputWords.Count < Math.Max(minWords, RewriteLimits.ShingleSize))
        {
            return 0;
        }

        var sourceShingles = Shingles(Words(source));
        var outputShingles = Shingles(outputWords);
        return outputShingles.Count == 0
            ? 0
            : (double)outputShingles.Count(sourceShingles.Contains) / outputShingles.Count;
    }

    private static HashSet<string> Shingles(IReadOnlyList<string> words)
    {
        var shingles = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + RewriteLimits.ShingleSize <= words.Count; i++)
        {
            shingles.Add(string.Join(' ', words.Skip(i).Take(RewriteLimits.ShingleSize)));
        }

        return shingles;
    }
}

/// <summary>Batch-level (structural) rules for <see cref="IRecipeRewriter"/>; breaking one throws ValidationException.</summary>
public sealed class RecipeRewriteBatchValidator : AbstractValidator<IReadOnlyList<RecipeRewriteSource>>
{
    public RecipeRewriteBatchValidator()
    {
        RuleFor(recipes => recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= RewriteLimits.MaxBatchRecipes)
            .WithMessage($"A batch holds 1 to {RewriteLimits.MaxBatchRecipes} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null))
            .WithMessage("A recipe is null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -")
            .Must(recipes => recipes.Sum(recipe => (long)RecipeRewriter.CharacterCount(recipe)) <= RewriteLimits.MaxBatchSourceCharacters)
            .WithMessage($"A batch holds at most {RewriteLimits.MaxBatchSourceCharacters} source characters; use AiBatchPlanner.PlanRecipeRewrite.")
            .OverridePropertyName("Recipes");
    }
}
