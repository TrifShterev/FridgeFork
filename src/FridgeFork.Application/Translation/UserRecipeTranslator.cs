using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Translation;

/// <summary>
/// <see cref="IUserRecipeTranslator"/> over <see cref="IStructuredAiClient"/>. One call per recipe:
/// <list type="number">
/// <item>normalises the recipe and checks its size limits, so an oversized recipe is never sent;</item>
/// <item>sends the fixed system instruction (language detection plus translation rules and the glossary) and the recipe as
/// the user turn: user text never enters the system instruction;</item>
/// <item>parses the answer strictly and validates it (see <see cref="UserRecipeOutputValidator"/>) before anything is used.</item>
/// </list>
/// The client retries the call once on the fallback model when the first model fails or breaks the schema or length bounds.
/// Provider and budget failures are logged and returned as <see cref="UserRecipeTranslationResult.Failed"/>. Stateless and thread-safe.
/// </summary>
public sealed partial class UserRecipeTranslator : IUserRecipeTranslator
{
    /// <summary>The output-token hint for one user-recipe call (two target languages).</summary>
    public const int MaxOutputTokens = 32_768;

    private readonly IStructuredAiClient _client;
    private readonly ILogger<UserRecipeTranslator> _logger;
    private readonly string _systemInstruction;

    public UserRecipeTranslator(IStructuredAiClient client, TranslationGlossary glossary, ILogger<UserRecipeTranslator> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(glossary);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _logger = logger;
        _systemInstruction = TranslationPrompts.UserRecipeSystemInstruction(glossary);
    }

    public async Task<UserRecipeTranslationResult> TranslateAsync(
        UserRecipeTranslationInput input,
        TranslationLanguage assumedSource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!assumedSource.IsSupported())
        {
            throw new ArgumentOutOfRangeException(nameof(assumedSource), assumedSource, "Unsupported language.");
        }

        var inputError = UserRecipeOutputValidator.PrepareInput(input, out var text);
        if (inputError is not null)
        {
            LogInputRejected(_logger, inputError);
            return new UserRecipeTranslationResult.Failed("The recipe was not sent: " + inputError);
        }

        AiJsonResponse response;
        try
        {
            response = await _client.GenerateJsonAsync(
                new AiJsonRequest(
                    AiTask.TranslateUserRecipe,
                    _systemInstruction,
                    TranslationPrompts.UserRecipeUserContent(assumedSource, text!),
                    AiResponseSchemas.UserRecipeTranslation(text!.IngredientNotes.Count, text.Steps.Count),
                    MaxOutputTokens),
                cancellationToken);
        }
        catch (AiBudgetExceededException ex)
        {
            LogBudgetExceeded(_logger, ex.Message);
            return new UserRecipeTranslationResult.Failed("The AI budget is used up: " + ex.Message);
        }
        catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderFailure(_logger, ex.StatusCode, ex.Message);
            return new UserRecipeTranslationResult.Failed("The AI provider failed: " + ex.Message);
        }

        if (response.FinishReason != AiFinishReason.Completed)
        {
            LogUnusableAnswer(_logger, $"The model finished with {response.FinishReason}.");
            return new UserRecipeTranslationResult.Failed($"The model finished with {response.FinishReason}.");
        }

        if (!AiJson.TryDeserialize<UserRecipeOutputPayload>(response.Json, out var output, out var parseError))
        {
            LogUnusableAnswer(_logger, parseError);
            return new UserRecipeTranslationResult.Failed(parseError);
        }

        var validationError = UserRecipeOutputValidator.CheckAnswer(text!, output, out var detectedCode, out var source, out var translations);
        if (validationError is not null)
        {
            LogUnusableAnswer(_logger, validationError);
            return new UserRecipeTranslationResult.Failed("The answer was rejected: " + validationError);
        }

        if (source is not { } detected)
        {
            // Unsupported language: nothing from the answer is used except the code.
            LogUnsupportedLanguage(_logger, detectedCode!);
            return new UserRecipeTranslationResult.UnsupportedLanguage(detectedCode!);
        }

        if (detected != assumedSource)
        {
            LogSourceDiffersFromAssumed(_logger, detected.ToIsoCode(), assumedSource.ToIsoCode());
        }

        return new UserRecipeTranslationResult.Translated(detected, translations);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "User recipe translation skipped, the recipe breaks an input rule: {Reason}")]
    private static partial void LogInputRejected(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User recipe translation failed, the AI budget is used up: {Reason}")]
    private static partial void LogBudgetExceeded(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User recipe translation failed, provider error (HTTP {StatusCode}): {Reason}")]
    private static partial void LogProviderFailure(ILogger logger, int? statusCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User recipe translation failed, the answer is unusable: {Reason}")]
    private static partial void LogUnusableAnswer(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "User recipe is in an unsupported language ({Detected}); nothing was stored")]
    private static partial void LogUnsupportedLanguage(ILogger logger, string detected);

    [LoggerMessage(Level = LogLevel.Information, Message = "User recipe is written in {Detected}, not the UI language {Assumed}; {Detected} becomes the source")]
    private static partial void LogSourceDiffersFromAssumed(ILogger logger, string detected, string assumed);
}
