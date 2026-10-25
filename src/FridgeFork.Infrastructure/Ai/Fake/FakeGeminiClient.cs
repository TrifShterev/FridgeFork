using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Wire;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// The default <see cref="IStructuredAiClient"/>. It is deterministic and offline: no network, no key, no cost.
/// Its answers are schema-valid and derived only from the request, so the same request always gets the same answer:
/// <list type="bullet">
/// <item>Translations prefix every non-empty field with the target code, e.g. <c>[en] Шопска салата</c>.
/// Empty descriptions stay empty. Item counts and order are kept.</item>
/// <item>Recipe classification uses keyword rules on title, category and ingredients (see <see cref="FakeClassificationRules"/>).</item>
/// <item>Product classification uses the glossary's ingredient categories and falls back to Pantry, not a staple.</item>
/// <item>Usage is an estimate of characters / 4 per side, with Calls = 1.</item>
/// </list>
/// This lets the importer dry-run map, classify, translate and load end to end, and lets tests and CI run with zero real calls.
/// </summary>
public sealed partial class FakeGeminiClient(TranslationGlossary glossary, ILogger<FakeGeminiClient> logger) : IStructuredAiClient
{
    private int _callCount;

    /// <summary>The number of calls served so far (for tests).</summary>
    public int CallCount => Volatile.Read(ref _callCount);

    public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var json = request.Task switch
        {
            AiTask.TranslateRecipes => TranslateRecipes(request.UserContent),
            AiTask.TranslateProducts => TranslateProducts(request.UserContent),
            AiTask.ClassifyRecipes => ClassifyRecipes(request.UserContent),
            AiTask.ClassifyProducts => ClassifyProducts(request.UserContent),
            _ => throw new NotSupportedException($"The fake AI client does not support {request.Task}."),
        };

        Interlocked.Increment(ref _callCount);
        var usage = new AiUsage(
            1,
            EstimateTokens(request.SystemInstruction) + EstimateTokens(request.UserContent),
            EstimateTokens(json));
        LogFakeCall(logger, request.Task, usage.InputTokens, usage.OutputTokens);
        return Task.FromResult(new AiJsonResponse(json, AiFinishReason.Completed, usage));
    }

    /// <summary>The fake translation of one field: <c>[xx] text</c>, or the text unchanged when it is empty.</summary>
    public static string Tag(string targetLanguage, string text) =>
        string.IsNullOrWhiteSpace(text) ? text : $"[{targetLanguage}] {text}";

    private static string TranslateRecipes(string userContent)
    {
        var input = AiJson.Deserialize<RecipeTranslationInputPayload>(userContent);
        var target = input.TargetLanguage;
        return AiJson.Serialize(new RecipeTranslationOutputPayload(
            input.Recipes.Select(recipe => new RecipeTextPayload(
                recipe.Key,
                Tag(target, recipe.Title),
                Tag(target, recipe.Description),
                recipe.Ingredients.Select(name => Tag(target, name)).ToArray(),
                recipe.Steps.Select(step => Tag(target, step)).ToArray())).ToArray()));
    }

    private static string TranslateProducts(string userContent)
    {
        var input = AiJson.Deserialize<ProductTranslationInputPayload>(userContent);
        var target = input.TargetLanguage;
        return AiJson.Serialize(new ProductTranslationOutputPayload(
            input.Products.Select(product => new ProductTextPayload(
                product.Key,
                Tag(target, product.Name),
                product.Synonyms.Select(synonym => Tag(target, synonym)).ToArray())).ToArray()));
    }

    private static string ClassifyRecipes(string userContent)
    {
        var input = AiJson.Deserialize<RecipeClassificationInputPayload>(userContent);
        return AiJson.Serialize(new RecipeClassificationOutputPayload(
            input.Recipes.Select(recipe => new RecipeClassificationResultPayload(
                recipe.Key,
                FakeClassificationRules.Course(recipe.Title, recipe.SourceCategory),
                FakeClassificationRules.Cuisine(recipe.Title, recipe.Description, recipe.Ingredients),
                FakeClassificationRules.Difficulty(recipe.StepCount, recipe.Ingredients.Count, recipe.Minutes))).ToArray()));
    }

    private string ClassifyProducts(string userContent)
    {
        var input = AiJson.Deserialize<ProductClassificationInputPayload>(userContent);
        return AiJson.Serialize(new ProductClassificationOutputPayload(
            input.Products.Select(product =>
            {
                var (category, staple) = FakeClassificationRules.Product(product.Name, glossary);
                return new ProductClassificationResultPayload(product.Key, category, staple);
            }).ToArray()));
    }

    private static long EstimateTokens(string text) => (text.Length + 3) / 4;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake AI {Task} call (offline, no cost): ~{InputTokens} input and ~{OutputTokens} output tokens (estimated)")]
    private static partial void LogFakeCall(ILogger logger, AiTask task, long inputTokens, long outputTokens);
}
