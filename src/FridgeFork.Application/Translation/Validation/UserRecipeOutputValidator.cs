using System.Text.RegularExpressions;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Input and output rules for the user-recipe path. Input: nothing is sent unless the recipe is within the size limits.
/// Output (<see cref="CheckAnswer"/>), nothing from the model is used unless all of these hold:
/// <list type="bullet">
/// <item><c>detectedLanguage</c> is exactly two lowercase letters;</item>
/// <item>for a supported language, there is exactly one entry for each of the two other languages and none for the source;</item>
/// <item>for an unsupported language, the answer's translations are ignored entirely;</item>
/// <item>every translated field is plain text within the output limits, empty exactly when its source is empty, with the same
/// number of notes and steps as the input and at most 3 x its source length + 40 characters.</item>
/// </list>
/// </summary>
public static partial class UserRecipeOutputValidator
{
    /// <summary>Normalises the input and checks its size rules. Returns an error message, or null and the normalised text.</summary>
    public static string? PrepareInput(UserRecipeTranslationInput input, out UserRecipeText? text)
    {
        ArgumentNullException.ThrowIfNull(input);
        text = null;

        var description = PlainTextRules.NormalizeBlock(input.Description);
        var notes = new List<UserRecipeNoteText>();
        foreach (var ingredient in input.Ingredients ?? [])
        {
            var note = PlainTextRules.NormalizeLine(ingredient.Note);
            if (note.Length == 0)
            {
                continue;
            }

            var name = PlainTextRules.NormalizeLine(ingredient.ProductName);
            if (name.Length > TranslationLimits.MaxIngredientNameLength)
            {
                name = name[..TranslationLimits.MaxIngredientNameLength];
            }

            notes.Add(new UserRecipeNoteText(ingredient.Position, name, note));
        }

        var normalized = new UserRecipeText(
            PlainTextRules.NormalizeLine(input.Title),
            description.Length == 0 ? null : description,
            notes,
            input.Steps?.Select(PlainTextRules.NormalizeBlock).ToArray() ?? []);

        // Title, description and steps follow the catalogue rules; notes have their own (longer) limit.
        var error = AiInputRules.CheckRecipe(new RecipeText(normalized.Title, normalized.Description, [], normalized.Steps));
        if (error is not null)
        {
            return error;
        }

        if ((input.Ingredients?.Count ?? 0) > TranslationLimits.MaxIngredients)
        {
            return $"ingredients has more than {TranslationLimits.MaxIngredients} items.";
        }

        for (var i = 0; i < notes.Count; i++)
        {
            error = PlainTextRules.Check(notes[i].Note, $"ingredientNotes[{i}]", TranslationLimits.MaxIngredientNoteLength, allowEmpty: false, allowNewLines: false);
            if (error is not null)
            {
                return error;
            }
        }

        if (normalized.CharacterCount > TranslationLimits.MaxRecipeSourceCharacters)
        {
            return $"The recipe is longer than {TranslationLimits.MaxRecipeSourceCharacters} characters in total.";
        }

        text = normalized;
        return null;
    }

    /// <summary>
    /// Checks a parsed answer against the recipe that was sent. Returns an error message, or null with the detected code.
    /// For a supported language, <paramref name="source"/> and the two <paramref name="translations"/> are set; for an
    /// unsupported one they are not (<paramref name="source"/> is null and the list is empty).
    /// </summary>
    public static string? CheckAnswer(
        UserRecipeText sent,
        UserRecipeOutputPayload output,
        out string? detectedCode,
        out TranslationLanguage? source,
        out IReadOnlyList<UserRecipeTranslation> translations)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(output);
        detectedCode = null;
        source = null;
        translations = [];

        var code = output.DetectedLanguage;
        if (code is null || !LanguageCode().IsMatch(code))
        {
            return "detectedLanguage must be two lowercase letters.";
        }

        detectedCode = code;
        if (!TranslationLanguages.TryParseIsoCode(code, out var detected) || !string.Equals(detected.ToIsoCode(), code, StringComparison.Ordinal))
        {
            return null;
        }

        if (output.Translations is null)
        {
            return "translations is missing.";
        }

        var results = new List<UserRecipeTranslation>();
        foreach (var target in detected.OtherLanguages())
        {
            var matches = output.Translations.Where(entry => entry is not null && string.Equals(entry.Language, target.ToIsoCode(), StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
            {
                return $"Expected exactly one '{target.ToIsoCode()}' translation, found {matches.Length}.";
            }

            var error = CheckLanguage(sent, matches[0], target, out var translation);
            if (error is not null)
            {
                return $"{target.ToIsoCode()}: {error}";
            }

            results.Add(translation!);
        }

        if (output.Translations.Count != results.Count)
        {
            return $"Expected {results.Count} translations, found {output.Translations.Count}.";
        }

        source = detected;
        translations = results;
        return null;
    }

    private static string? CheckLanguage(UserRecipeText sent, UserRecipeLanguagePayload entry, TranslationLanguage target, out UserRecipeTranslation? translation)
    {
        translation = null;

        var error = TranslationOutputValidator.CheckField(sent.Title, entry.Title, "title", TranslationLimits.MaxOutputTitleLength, multiline: false)
            ?? TranslationOutputValidator.CheckField(sent.Description ?? string.Empty, entry.Description, "description", TranslationLimits.MaxOutputDescriptionLength, multiline: true)
            ?? CheckList(sent.IngredientNotes.Select(note => note.Note).ToArray(), entry.IngredientNotes, "ingredientNotes", TranslationLimits.MaxOutputIngredientNoteLength, multiline: false)
            ?? CheckList(sent.Steps, entry.Steps, "steps", TranslationLimits.MaxOutputStepLength, multiline: true);
        if (error is not null)
        {
            return error;
        }

        var description = entry.Description.Trim();
        var notes = new Dictionary<int, string>(sent.IngredientNotes.Count);
        for (var i = 0; i < sent.IngredientNotes.Count; i++)
        {
            notes[sent.IngredientNotes[i].Position] = entry.IngredientNotes[i].Trim();
        }

        translation = new UserRecipeTranslation(
            target,
            entry.Title.Trim(),
            description.Length == 0 ? null : description,
            entry.Steps.Select(step => step.Trim()).ToArray(),
            notes);
        return null;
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
            var error = TranslationOutputValidator.CheckField(source[i], output[i], $"{field}[{i}]", maxLength, multiline);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    [GeneratedRegex("^[a-z]{2}\\z")]
    private static partial Regex LanguageCode();
}
