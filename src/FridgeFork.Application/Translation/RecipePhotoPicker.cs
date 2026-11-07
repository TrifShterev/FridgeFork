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
/// <item>retries the whole call once on the fallback model (<see cref="AiModelTier.Fallback"/>) when the primary answer is
/// Truncated, Blocked or unparsable, and throws <see cref="AiClientException"/> only when that fails too (or there is no
/// fallback model); <see cref="AiBudgetExceededException"/> and provider failures propagate, so the caller retries the batch later;</item>
/// <item>validates a good answer (see <see cref="PhotoPickOutputValidator"/>). Recipes whose slug is not in their own
/// candidates (or is malformed), that are duplicated or that are missing go in ONE follow-up call on the fallback model,
/// validated the same way (still invalid is "no match", still missing is undecided). A valid empty slug is a decision and is not retried.
/// If the follow-up cannot run, the primary answer is used as it is;</item>
/// <item>returns only validated entries.</item>
/// </list>
/// The client itself retries once on the fallback model when the first model fails or breaks the schema or length bounds
/// (also a stop with no answer); an answer flagged <see cref="AiJsonResponse.FromFallback"/> is never sent to the fallback
/// model again, so a chunk costs at most one primary and one fallback call. Stateless and thread-safe.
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
        var response = await CallAsync(chunk, AiModelTier.Primary, cancellationToken);
        var unusable = Unusable(response, out var output);

        // 1. A cut-off, blocked or unparsable primary answer: the whole chunk goes once to the fallback model. (A stop with
        // no answer at all was already retried by the client on the fallback model, so it is not retried again here.)
        // If the client already answered from the fallback model (its own retry), the fallback is spent: no second call.
        var wholeChunkOnFallback = response.FromFallback;
        if (unusable is not null)
        {
            LogUnusableAnswer(_logger, chunk.Length, unusable);
            var failure = new AiClientException("The photo pick answer is unusable: " + unusable);
            if (response.FromFallback || (response.FinishReason == AiFinishReason.Other && string.IsNullOrWhiteSpace(response.Json)))
            {
                throw failure;
            }

            var retried = await TryFallbackAsync(chunk, cancellationToken);
            if (retried is null)
            {
                throw failure;
            }

            var retriedUnusable = Unusable(retried, out output);
            if (retriedUnusable is not null)
            {
                LogUnusableAnswer(_logger, chunk.Length, "Fallback model: " + retriedUnusable);
                throw new AiClientException("The photo pick answer is unusable on the fallback model too: " + retriedUnusable);
            }

            LogFallbackUsed(_logger, chunk.Length, chunk.Length, 0, 0, 0, unusable);
            wholeChunkOnFallback = true;
        }

        // The fallback model's answer is final: its invalid slugs become "no match" and its missing recipes stay undecided.
        if (wholeChunkOnFallback)
        {
            return Finish(chunk, PhotoPickOutputValidator.Validate(chunk, output!));
        }

        // 2. A valid primary answer: recipes with a slug outside their own candidates, a malformed slug, a duplicate entry
        // or no entry go in ONE follow-up call to the fallback model. A valid empty slug ("none fits") is a decision, so it is not retried.
        var evaluation = PhotoPickOutputValidator.Evaluate(chunk, output!);
        if (evaluation.Retry.Count == 0)
        {
            return Finish(chunk, evaluation.Decided);
        }

        var followUp = await TryFallbackAsync(evaluation.Retry, cancellationToken);
        if (followUp is null)
        {
            // No fallback model, or the follow-up call failed: keep today's behaviour for what the primary answered
            // (an invalid slug is "no match", a duplicate keeps its first entry) and leave the missing recipes undecided.
            var retryRefs = evaluation.Retry.Select(request => request.RecipeRef).ToHashSet(StringComparer.Ordinal);
            var asPrimaryAnswered = PhotoPickOutputValidator.Validate(chunk, output!).Where(pick => retryRefs.Contains(pick.RecipeRef));
            return Finish(chunk, [.. evaluation.Decided, .. asPrimaryAnswered]);
        }

        LogFallbackUsed(
            _logger,
            evaluation.Retry.Count,
            chunk.Length,
            evaluation.InvalidSlugCount,
            evaluation.MissingCount,
            evaluation.DuplicatedCount,
            "the primary answer was incomplete or had slugs outside the candidate lists");
        var followUpUnusable = Unusable(followUp, out var followUpOutput);
        if (followUpUnusable is not null)
        {
            // The recipes stay undecided (they are retried in a later cycle) rather than being marked "no match" without an answer.
            LogUnusableAnswer(_logger, evaluation.Retry.Count, "Fallback follow-up: " + followUpUnusable);
            return Finish(chunk, evaluation.Decided);
        }

        // Same validation as the primary answer: an invalid slug is "no match", a missing recipe is undecided.
        return Finish(chunk, [.. evaluation.Decided, .. PhotoPickOutputValidator.Validate(evaluation.Retry, followUpOutput!)]);
    }

    /// <summary>Why an answer cannot be used (a null means it is usable and <paramref name="output"/> is set).</summary>
    private static string? Unusable(AiJsonResponse response, out RecipePhotoOutputPayload? output)
    {
        output = null;
        if (response.FinishReason != AiFinishReason.Completed)
        {
            return $"the model finished with {response.FinishReason}.";
        }

        return AiJson.TryDeserialize<RecipePhotoOutputPayload>(response.Json, out output, out var parseError) ? null : parseError;
    }

    /// <summary>One call. Provider failures are logged and propagate (the client has already tried the fallback model); budget exhaustion propagates unchanged.</summary>
    private async Task<AiJsonResponse> CallAsync(IReadOnlyList<PhotoPickRequest> requests, AiModelTier tier, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.GenerateJsonAsync(
                new AiJsonRequest(
                    AiTask.PickRecipePhoto,
                    _systemInstruction,
                    PhotoPickPrompts.UserContent(requests),
                    AiResponseSchemas.RecipePhotoPicks(requests.Count),
                    MaxOutputTokens,
                    tier),
                cancellationToken);
        }
        catch (AiBudgetExceededException)
        {
            throw;
        }
        catch (AiFallbackUnavailableException)
        {
            throw;
        }
        catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderFailure(_logger, requests.Count, ex.StatusCode, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// One call to the fallback model for <paramref name="requests"/>. Returns null when there is no fallback model, or when
    /// the call failed (it is logged): the caller then keeps what it has. A used-up budget or a cancellation propagates.
    /// </summary>
    private async Task<AiJsonResponse?> TryFallbackAsync(IReadOnlyList<PhotoPickRequest> requests, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(requests, AiModelTier.Fallback, cancellationToken);
        }
        catch (AiFallbackUnavailableException)
        {
            return null;
        }
        catch (AiBudgetExceededException)
        {
            throw;
        }
        catch (AiClientException) when (!cancellationToken.IsCancellationRequested)
        {
            // Already logged by CallAsync.
            return null;
        }
    }

    /// <summary>Puts the picks in the order of the chunk and logs a short count when some recipes stay undecided.</summary>
    private IReadOnlyList<PhotoPick> Finish(PhotoPickRequest[] chunk, IReadOnlyList<PhotoPick> picks)
    {
        if (picks.Count < chunk.Length)
        {
            LogIncompleteAnswer(_logger, picks.Count, chunk.Length);
        }

        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < chunk.Length; i++)
        {
            order[chunk[i].RecipeRef] = i;
        }

        return [.. picks.OrderBy(pick => order[pick.RecipeRef])];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo pick sent {FallbackCount} of {RecipeCount} recipes to the fallback model ({InvalidSlugCount} invalid slug, {MissingCount} missing, {DuplicatedCount} duplicated). Reason: {Reason}")]
    private static partial void LogFallbackUsed(ILogger logger, int fallbackCount, int recipeCount, int invalidSlugCount, int missingCount, int duplicatedCount, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick request {RecipeRef} was not sent: {Reason}")]
    private static partial void LogRequestRejected(ILogger logger, string recipeRef, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick for {RecipeCount} recipes failed, provider error (HTTP {StatusCode}): {Reason}")]
    private static partial void LogProviderFailure(ILogger logger, int recipeCount, int? statusCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo pick for {RecipeCount} recipes failed, the answer is unusable: {Reason}")]
    private static partial void LogUnusableAnswer(ILogger logger, int recipeCount, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo pick answered {PickCount} of {RecipeCount} recipes; the others stay undecided")]
    private static partial void LogIncompleteAnswer(ILogger logger, int pickCount, int recipeCount);
}
