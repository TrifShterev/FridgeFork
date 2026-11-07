using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Translation;

/// <summary>
/// <see cref="IRecipePhotoPicker"/> over <see cref="IStructuredAiClient"/>. Per call of up to
/// <see cref="PhotoPickLimits.MaxBatchRecipes"/> recipes:
/// <list type="number">
/// <item>normalises and checks each request, and drops invalid, duplicate and candidate-less ones (they get no result);</item>
/// <item>sends the fixed system instruction and the recipes as the user turn: recipe and photo text never enters the system instruction;</item>
/// <item>throws <see cref="AiClientException"/> for a Truncated, Blocked or unparsable answer, and lets
/// <see cref="AiBudgetExceededException"/> and provider failures propagate, so the caller retries the batch later;</item>
/// <item>validates the answer (see <see cref="PhotoPickOutputValidator"/>) and returns only the validated entries.</item>
/// </list>
/// The client retries the call once on the fallback model when the first model fails or breaks the schema or length bounds.
/// Stateless and thread-safe.
/// </summary>
public sealed partial class RecipePhotoPicker : IRecipePhotoPicker
{
    /// <summary>The output-token hint for one call: 20 picks are about 1,000 tokens, so this leaves room for a model that thinks first.</summary>
    public const int MaxOutputTokens = 4_096;

    private readonly IStructuredAiClient _client;
    private readonly ILogger<RecipePhotoPicker> _logger;
    private readonly string _systemInstruction = PhotoPickPrompts.SystemInstruction();

    public RecipePhotoPicker(IStructuredAiClient client, ILogger<RecipePhotoPicker> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _logger = logger;
    }

    public async Task<IReadOnlyList<PhotoPick>> PickAsync(
        IReadOnlyList<PhotoPickRequest> batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var accepted = new List<PhotoPickRequest>(batch.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in batch)
        {
            var prepared = PhotoPickInputRules.Prepare(request, out var reason);
            if (prepared is null)
            {
                LogRequestRejected(_logger, request?.RecipeRef ?? "(null)", reason!);
            }
            else if (!seen.Add(prepared.RecipeRef))
            {
                LogRequestRejected(_logger, prepared.RecipeRef, "The recipe reference appears twice in the batch.");
            }
            else
            {
                accepted.Add(prepared);
            }
        }

        var picks = new List<PhotoPick>(accepted.Count);
        foreach (var chunk in accepted.Chunk(PhotoPickLimits.MaxBatchRecipes))
        {
            picks.AddRange(await PickChunkAsync(chunk, cancellationToken));
        }

        return picks;
    }

    private async Task<IReadOnlyList<PhotoPick>> PickChunkAsync(PhotoPickRequest[] chunk, CancellationToken cancellationToken)
    {
        AiJsonResponse response;
        try
        {
            response = await _client.GenerateJsonAsync(
                new AiJsonRequest(
                    AiTask.PickRecipePhoto,
                    _systemInstruction,
                    PhotoPickPrompts.UserContent(chunk),
                    AiResponseSchemas.RecipePhotoPicks(chunk.Length),
                    MaxOutputTokens),
                cancellationToken);
        }
        catch (AiBudgetExceededException)
        {
            throw;
        }
        catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderFailure(_logger, chunk.Length, ex.StatusCode, ex.Message);
            throw;
        }

        if (response.FinishReason != AiFinishReason.Completed)
        {
            LogUnusableAnswer(_logger, chunk.Length, $"The model finished with {response.FinishReason}.");
            throw new AiClientException($"The photo pick answer is unusable: the model finished with {response.FinishReason}.");
        }

        if (!AiJson.TryDeserialize<RecipePhotoOutputPayload>(response.Json, out var output, out var parseError))
        {
            LogUnusableAnswer(_logger, chunk.Length, parseError);
            throw new AiClientException("The photo pick answer is unusable: " + parseError);
        }

        var picks = PhotoPickOutputValidator.Validate(chunk, output);
        if (picks.Count < chunk.Length)
        {
            LogIncompleteAnswer(_logger, picks.Count, chunk.Length);
        }

        return picks;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick request {RecipeRef} was not sent: {Reason}")]
    private static partial void LogRequestRejected(ILogger logger, string recipeRef, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick for {RecipeCount} recipes failed, provider error (HTTP {StatusCode}): {Reason}")]
    private static partial void LogProviderFailure(ILogger logger, int recipeCount, int? statusCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick for {RecipeCount} recipes failed, the answer is unusable: {Reason}")]
    private static partial void LogUnusableAnswer(ILogger logger, int recipeCount, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo pick answered {PickCount} of {RecipeCount} recipes; the others stay undecided")]
    private static partial void LogIncompleteAnswer(ILogger logger, int pickCount, int recipeCount);
}
