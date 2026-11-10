using FridgeFork.Application.Translation.Wire;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Checks a parsed structuring answer against the recipes that were sent. An entry is accepted only when all of these hold:
/// <list type="bullet">
/// <item>its key was sent and appears exactly once in the answer;</item>
/// <item>course, cuisine and difficulty are codes from <see cref="ClassificationVocabulary"/> (ordinal), and the unit of
/// every row is one of <see cref="StructuringVocabulary.UnitCodes"/>;</item>
/// <item>total minutes are 1 to <see cref="RecipeStructuringLimits.MaxTotalMinutes"/>, servings 1 to
/// <see cref="RecipeStructuringLimits.MaxServings"/>;</item>
/// <item>it has exactly one row per input ingredient line;</item>
/// <item>a row that is not skipped has a non-empty single-line plain-text product (at most 80 characters, and not much
/// longer than its source line), an amount in range with the unit's rules (no amount for ToTaste and Unspecified, a positive
/// amount otherwise), an AmountMax that is kept only when above the amount, and a single-line note of at most 100 characters;</item>
/// <item>no product or note is more than 20 characters longer than the line it came from, which catches invented or injected content.</item>
/// </list>
/// Accepted text is trimmed and products are lower-cased. A skipped row is normalised to an empty row. Keys in the answer
/// that were never sent are ignored.
/// </summary>
public static class StructuringOutputValidator
{
    public static AiBatchResult<StructuredRecipe> ValidateRecipes(
        IReadOnlyList<RecipeStructureInput> sources,
        RecipeStructureOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<StructuredRecipe>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Recipes, o => o.Key, language: null, failures))
        {
            var error = CheckRecipe(source, item, out var recipe);
            if (error is null)
            {
                accepted.Add(recipe!);
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, null, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<StructuredRecipe>(accepted, failures, AiUsage.Zero);
    }

    /// <summary>Checks one structured recipe. Returns an error message, or null and the normalised recipe.</summary>
    public static string? CheckRecipe(RecipeStructureInput source, RecipeStructureResultPayload output, out StructuredRecipe? recipe)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        recipe = null;

        var error = CheckCode(output.Course, "course", ClassificationVocabulary.Course.All)
            ?? CheckCode(output.Cuisine, "cuisine", ClassificationVocabulary.Cuisine.All)
            ?? CheckCode(output.Difficulty, "difficulty", ClassificationVocabulary.Difficulty.All);
        if (error is not null)
        {
            return error;
        }

        if (output.TotalMinutes is < 1 or > RecipeStructuringLimits.MaxTotalMinutes)
        {
            return $"totalMinutes must be between 1 and {RecipeStructuringLimits.MaxTotalMinutes}.";
        }

        if (output.BaseServings is < 1 or > RecipeStructuringLimits.MaxServings)
        {
            return $"baseServings must be between 1 and {RecipeStructuringLimits.MaxServings}.";
        }

        if (output.Ingredients is null)
        {
            return "ingredients is missing.";
        }

        if (output.Ingredients.Count != source.IngredientLines.Count)
        {
            return $"ingredients has {output.Ingredients.Count} rows; the recipe has {source.IngredientLines.Count} lines.";
        }

        var rows = new StructuredIngredient[output.Ingredients.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            error = CheckRow(source.IngredientLines[i], output.Ingredients[i], $"ingredients[{i}]", out var row);
            if (error is not null)
            {
                return error;
            }

            rows[i] = row!;
        }

        recipe = new StructuredRecipe(source.Key, output.Course, output.Cuisine, output.Difficulty, output.TotalMinutes, output.BaseServings, rows);
        return null;
    }

    private static string? CheckRow(string line, IngredientRowPayload? row, string field, out StructuredIngredient? result)
    {
        result = null;
        if (row is null)
        {
            return $"{field} is missing.";
        }

        if (!StructuringVocabulary.TryParseUnit(row.Unit, out var unit))
        {
            return $"{field}.unit '{Shorten(row.Unit)}' is not one of: {string.Join(", ", StructuringVocabulary.UnitCodes)}.";
        }

        if (row.Skip)
        {
            result = new StructuredIngredient(string.Empty, null, null, Unit.Unspecified, Optional: false, Note: null, Skip: true);
            return null;
        }

        var maxText = line.Trim().Length + RecipeStructuringLimits.OutputSlack;
        var error = PlainTextRules.Check(row.Product, $"{field}.product", RecipeStructuringLimits.MaxProductLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(row.Note, $"{field}.note", RecipeStructuringLimits.MaxNoteLength, allowEmpty: true, allowNewLines: false);
        if (error is not null)
        {
            return error;
        }

        var product = row.Product.Trim().ToLowerInvariant();
        var note = row.Note.Trim();
        if (product.Length > maxText)
        {
            return $"{field}.product is longer than its source line.";
        }

        if (note.Length > maxText)
        {
            return $"{field}.note is longer than its source line.";
        }

        if (row.Amount < 0 || row.AmountMax < 0 || row.Amount > RecipeStructuringLimits.MaxAmount || row.AmountMax > RecipeStructuringLimits.MaxAmount)
        {
            return $"{field}.amount must be between 0 and {RecipeStructuringLimits.MaxAmount}.";
        }

        decimal? amount;
        decimal? amountMax;
        if (StructuringVocabulary.IsAmountless(unit))
        {
            // "to taste" and "unspecified" never carry an amount: a stray number is dropped rather than failing the recipe.
            amount = null;
            amountMax = null;
        }
        else
        {
            if (row.Amount <= 0)
            {
                return $"{field}.amount must be greater than 0 for unit {unit}.";
            }

            amount = row.Amount;

            // The top of a range must be above the amount. A top that is not (0 for "none", or equal) is simply no range.
            amountMax = row.AmountMax > row.Amount ? row.AmountMax : null;
        }

        result = new StructuredIngredient(product, amount, amountMax, unit, row.Optional, note.Length == 0 ? null : note, Skip: false);
        return null;
    }

    private static string? CheckCode(string? value, string field, IReadOnlyList<string> allowed) =>
        value is not null && allowed.Contains(value, StringComparer.Ordinal)
            ? null
            : $"{field} '{Shorten(value)}' is not one of: {string.Join(", ", allowed)}.";

    private static string Shorten(string? value) =>
        value is null ? "null" : value.Length <= 40 ? value : string.Concat(value.AsSpan(0, 40), "...");
}
