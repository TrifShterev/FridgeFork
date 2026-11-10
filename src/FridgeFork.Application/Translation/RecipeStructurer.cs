using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Translation;

/// <summary>
/// Turns batches of English recipes into structured data: course, cuisine, difficulty, total minutes, base servings, and one
/// canonical ingredient row (product, metric amount and unit, optional flag, note) per free-text ingredient line (port;
/// implemented by <see cref="RecipeStructurer"/> over <c>IStructuredAiClient</c>). Used by the importer for the English CSV source.
/// <list type="bullet">
/// <item>A batch holds 1-25 recipes (<see cref="RecipeStructuringLimits.MaxBatchRecipes"/>). Each recipe needs a title and 1-60
/// non-empty ingredient lines of at most 300 characters; steps are only context (shortened before sending).</item>
/// <item>Batch-level mistakes (size, null items, duplicate or malformed keys) throw <c>FluentValidation.ValidationException</c>.
/// Item-level problems never throw: they come back as <see cref="AiItemFailure"/>s (with <c>Language</c> null), exactly as for
/// <see cref="ICatalogueClassifier"/>. Failures other than <see cref="AiFailureReason.InputRejected"/> are worth a retry on a later run.</item>
/// <item>Provider failures throw <see cref="AiClientException"/>; a used-up budget throws <see cref="AiBudgetExceededException"/>.</item>
/// <item>Every accepted recipe has exactly as many ingredient rows as input lines, in the same order. A line that is not an
/// ingredient comes back with <see cref="StructuredIngredient.Skip"/> set.</item>
/// </list>
/// </summary>
public interface IRecipeStructurer
{
    Task<AiBatchResult<StructuredRecipe>> StructureRecipesAsync(
        IReadOnlyList<RecipeStructureInput> recipes,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IRecipeStructurer"/> over <see cref="IStructuredAiClient"/>, with the same pipeline as
/// <see cref="CatalogueClassifier"/>: validate the batch, normalise and check each recipe, one call (halved when the answer is
/// cut off), strict validation of the answer. The client already retries once on the fallback model when the primary model fails
/// or its answer breaks the schema or length bounds. On top of that, recipes whose answer was well-formed but wrong in content
/// (a different number of rows, an unknown unit, an amount out of range, a missing entry) go in ONE follow-up call on the
/// fallback model (<see cref="AiModelTier.Fallback"/>), unless the client already answered from the fallback model in this call.
/// </summary>
public sealed partial class RecipeStructurer(IStructuredAiClient client, ILogger<RecipeStructurer> logger) : IRecipeStructurer
{
    /// <summary>The output-token hint for one call: 25 recipes of about 15 rows each are roughly 20,000 tokens.</summary>
    public const int MaxOutputTokens = 32_768;

    private static readonly RecipeStructureBatchValidator BatchValidator = new();
    private readonly string _systemInstruction = StructuringPrompts.SystemInstruction();

    public async Task<AiBatchResult<StructuredRecipe>> StructureRecipesAsync(
        IReadOnlyList<RecipeStructureInput> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await BatchValidator.ValidateAndThrowAsync(recipes, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeStructureInput>();
        foreach (var recipe in recipes)
        {
            var normalized = AiInputRules.Normalize(recipe);
            var error = AiInputRules.CheckRecipeForStructuring(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(recipe.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<StructuredRecipe>([], failures, AiUsage.Zero);
        }

        var tracking = new FallbackTrackingClient(client);
        var result = await RunAsync(tracking, accepted, AiModelTier.Primary, cancellationToken);

        // One follow-up on the fallback model for what the primary model got wrong, unless the client already used the fallback model.
        var failedKeys = result.Failures.Select(failure => failure.Key).ToHashSet(StringComparer.Ordinal);
        if (failedKeys.Count > 0 && !tracking.UsedFallback)
        {
            var retry = accepted.Where(recipe => failedKeys.Contains(recipe.Key)).ToArray();
            var retried = await TryFallbackAsync(retry, cancellationToken);
            if (retried is not null)
            {
                LogFallbackUsed(logger, retry.Length, accepted.Count, retried.Items.Count);
                result = new AiBatchResult<StructuredRecipe>(
                    [.. result.Items, .. retried.Items],
                    [.. result.Failures.Where(failure => !failedKeys.Contains(failure.Key)), .. retried.Failures],
                    result.Usage + retried.Usage);
            }
        }

        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var recipe in accepted)
        {
            order[recipe.Key] = order.Count;
        }

        return new AiBatchResult<StructuredRecipe>(
            [.. result.Items.OrderBy(item => order[item.Key])],
            [.. failures, .. result.Failures],
            result.Usage);
    }

    private Task<AiBatchResult<StructuredRecipe>> RunAsync(
        IStructuredAiClient aiClient,
        IReadOnlyList<RecipeStructureInput> items,
        AiModelTier tier,
        CancellationToken cancellationToken) =>
        AiBatchRunner.RunAsync<RecipeStructureInput, RecipeStructureOutputPayload, StructuredRecipe>(
            aiClient,
            items,
            recipe => recipe.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.StructureRecipes,
                _systemInstruction,
                StructuringPrompts.UserContent(chunk),
                AiResponseSchemas.RecipeStructure(chunk.Count),
                MaxOutputTokens,
                tier),
            StructuringOutputValidator.ValidateRecipes,
            cancellationToken);

    /// <summary>The follow-up call on the fallback model. Null when there is no fallback model or the call failed (logged): the caller keeps what it has.</summary>
    private async Task<AiBatchResult<StructuredRecipe>?> TryFallbackAsync(IReadOnlyList<RecipeStructureInput> items, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(client, items, AiModelTier.Fallback, cancellationToken);
        }
        catch (AiFallbackUnavailableException)
        {
            return null;
        }
        catch (AiBudgetExceededException)
        {
            throw;
        }
        catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogFallbackFailed(logger, items.Count, ex.StatusCode, ex.Message);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe structuring sent {FallbackCount} of {RecipeCount} recipes to the fallback model because the primary answer was unusable for them; {SuccessCount} succeeded")]
    private static partial void LogFallbackUsed(ILogger logger, int fallbackCount, int recipeCount, int successCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe structuring fallback call for {RecipeCount} recipes failed (HTTP {StatusCode}): {Reason}")]
    private static partial void LogFallbackFailed(ILogger logger, int recipeCount, int? statusCode, string reason);

    /// <summary>Remembers whether any answer in one structuring call came from the fallback model, so the call is not sent there a second time.</summary>
    private sealed class FallbackTrackingClient(IStructuredAiClient inner) : IStructuredAiClient
    {
        private int _usedFallback;

        public bool UsedFallback => Volatile.Read(ref _usedFallback) != 0;

        public async Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
        {
            var response = await inner.GenerateJsonAsync(request, cancellationToken);
            if (response.FromFallback)
            {
                Volatile.Write(ref _usedFallback, 1);
            }

            return response;
        }
    }
}
