namespace FridgeFork.Application.Translation;

/// <summary>
/// Checks the language of a user-written recipe and translates it into the two other supported languages (port;
/// implemented by <see cref="UserRecipeTranslator"/> over the AI client registered by <c>AddAi()</c>).
/// <para>
/// One model call (the instant model, with the one-shot fallback to the second model) both detects the language and
/// translates. A detected bg, en or fi becomes the source, even when it differs from <c>assumedSource</c> (the UI
/// language); an unsupported language comes back as <see cref="UserRecipeTranslationResult.UnsupportedLanguage"/> and no
/// model output is used. The implementation never throws for provider failures (<see cref="Ai.AiClientException"/>,
/// <see cref="Ai.AiBudgetExceededException"/>), for unusable or invalid model output, or for input that breaks a size
/// rule: all of these come back as <see cref="UserRecipeTranslationResult.Failed"/> (and are logged). Only a cancelled token
/// or a programming error (null arguments) throws.
/// </para>
/// </summary>
public interface IUserRecipeTranslator
{
    Task<UserRecipeTranslationResult> TranslateAsync(
        UserRecipeTranslationInput input,
        TranslationLanguage assumedSource,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The text of a user recipe, in the language the author wrote it in. Self-contained (no Admin or Domain types): the caller
/// maps its own recipe record to this. Limits (checked before anything is sent; breaking one gives <c>Failed</c>): title 1-200
/// characters, description at most 2,000, at most 60 ingredients, ingredient notes at most 400 characters, at most 40 steps of
/// 1-1,500 characters, and 12,000 characters in total. Single-line fields (title, notes) may not contain line breaks.
/// </summary>
/// <param name="Title">Required.</param>
/// <param name="Description">Null or blank when there is none.</param>
/// <param name="Ingredients">Every ingredient row, in order. Only rows with a note are translated.</param>
/// <param name="Steps">The step texts, in order.</param>
public sealed record UserRecipeTranslationInput(
    string Title,
    string? Description,
    IReadOnlyList<UserRecipeIngredientInput> Ingredients,
    IReadOnlyList<string> Steps);

/// <summary>One ingredient row. <c>ProductName</c> is the product's name in the source language, sent as context for the note.</summary>
/// <param name="Position">The 1-based ingredient position; the translated note comes back under it.</param>
/// <param name="ProductName">The product name (context only; it is not translated).</param>
/// <param name="Note">The author's note, or null/blank when there is none.</param>
public sealed record UserRecipeIngredientInput(int Position, string ProductName, string? Note);

/// <summary>One language of a translated user recipe. Same shape as the persistence port's machine translation.</summary>
/// <param name="Language">The target language (never the source).</param>
/// <param name="Title">Translated title.</param>
/// <param name="Description">Translated description, or null when the source has none.</param>
/// <param name="StepTexts">One text per step, in step order (as many as the input had).</param>
/// <param name="IngredientNotes">Translated notes by 1-based ingredient position; positions without a note have no entry.</param>
public sealed record UserRecipeTranslation(
    TranslationLanguage Language,
    string Title,
    string? Description,
    IReadOnlyList<string> StepTexts,
    IReadOnlyDictionary<int, string> IngredientNotes);

/// <summary>The outcome of <see cref="IUserRecipeTranslator.TranslateAsync"/>: exactly one of the three nested cases.</summary>
public abstract record UserRecipeTranslationResult
{
    private UserRecipeTranslationResult()
    {
    }

    /// <summary>
    /// The language is bg, en or fi. <c>Source</c> is the detected language (it may differ from the assumed one);
    /// <c>Translations</c> holds exactly two entries, one for each other language, in the order bg, en, fi. All or nothing:
    /// when either language fails validation, the whole result is <see cref="Failed"/>.
    /// </summary>
    public sealed record Translated(TranslationLanguage Source, IReadOnlyList<UserRecipeTranslation> Translations) : UserRecipeTranslationResult;

    /// <summary>The recipe is written in another language. <c>DetectedCode</c> is a two-letter lowercase ISO 639-1 code ("xx" when the model could not tell).</summary>
    public sealed record UnsupportedLanguage(string DetectedCode) : UserRecipeTranslationResult;

    /// <summary>No usable answer (provider or budget failure, invalid output, or input over the size limits). <c>Reason</c> is for logs and support, not for users.</summary>
    public sealed record Failed(string Reason) : UserRecipeTranslationResult;
}

/// <summary>A normalised user recipe, as put into the prompt. Built by <see cref="UserRecipeTranslator"/>.</summary>
public sealed record UserRecipeText(
    string Title,
    string? Description,
    IReadOnlyList<UserRecipeNoteText> IngredientNotes,
    IReadOnlyList<string> Steps)
{
    /// <summary>Total characters of all fields: the unit of the size budget.</summary>
    public int CharacterCount =>
        Title.Length
        + (Description?.Length ?? 0)
        + IngredientNotes.Sum(note => note.Ingredient.Length + note.Note.Length)
        + Steps.Sum(step => step.Length);
}

/// <summary>An ingredient note with the product name it belongs to, and the ingredient position it is stored under.</summary>
public sealed record UserRecipeNoteText(int Position, string Ingredient, string Note);
