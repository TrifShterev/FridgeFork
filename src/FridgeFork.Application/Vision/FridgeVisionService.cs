using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Vision;

/// <summary>
/// <see cref="IFridgeVisionService"/> over <see cref="IStructuredAiClient"/>. One request: the fixed system instruction, a
/// text part and the image as the user turn, the strict schema, no tools. The client itself retries once on the vision
/// fallback model when the first call fails or breaks the schema. When the answer that comes back is still unusable
/// (cut off, blocked, or not valid for <see cref="FridgeVisionResultValidator"/>) and has not already come from the fallback,
/// the request is sent once to the fallback tier. After that the service throws <see cref="FridgeVisionUnavailableException"/>.
/// Image bytes, base64 and the model's raw text are never logged. Stateless and thread-safe.
/// </summary>
public sealed partial class FridgeVisionService(
    IStructuredAiClient client,
    TimeProvider timeProvider,
    ILogger<FridgeVisionService> logger) : IFridgeVisionService
{
    public async Task<FridgeVisionResult> DetectAsync(FridgeVisionImage image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Bytes.IsEmpty || string.IsNullOrWhiteSpace(image.ContentType))
        {
            throw new ArgumentException("The image is empty or has no content type.", nameof(image));
        }

        var started = timeProvider.GetTimestamp();
        var usage = AiUsage.Zero;
        var request = new AiJsonRequest(
            AiTask.DetectFridgeProducts,
            FridgeVisionPrompts.SystemInstruction,
            FridgeVisionPrompts.UserText,
            FridgeVisionPrompts.Schema,
            FridgeVisionPrompts.MaxOutputTokens,
            AiModelTier.Primary,
            [new AiImagePart(image.Bytes, image.ContentType)]);

        AiJsonResponse response;
        try
        {
            response = await client.GenerateJsonAsync(request, cancellationToken);
        }
        catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderFailure(logger, ex.StatusCode, ex.Message);
            throw new FridgeVisionUnavailableException("The vision provider failed: " + ex.Message, ex);
        }

        usage += response.Usage;
        var problem = Check(response, out var validated);
        if (problem is not null && !response.FromFallback)
        {
            LogRetryOnFallback(logger, problem);
            try
            {
                response = await client.GenerateJsonAsync(request with { Tier = AiModelTier.Fallback }, cancellationToken);
            }
            catch (AiClientException ex) when (!cancellationToken.IsCancellationRequested)
            {
                LogProviderFailure(logger, ex.StatusCode, ex.Message);
                throw new FridgeVisionUnavailableException("The vision fallback failed: " + ex.Message, ex);
            }

            usage += response.Usage;
            problem = Check(response, out validated);
        }

        if (problem is not null || validated is null)
        {
            LogUnusable(logger, problem ?? "unknown");
            throw new FridgeVisionUnavailableException("No vision model gave a usable answer: " + problem);
        }

        var elapsed = timeProvider.GetElapsedTime(started);
        LogDetected(logger, response.Model ?? "unknown", response.FromFallback, validated.Items.Count, validated.Dropped, validated.ImageQuality, elapsed.TotalMilliseconds);
        return new FridgeVisionResult(
            validated.ImageQuality,
            validated.Items,
            response.Model ?? "unknown",
            response.FromFallback,
            usage,
            elapsed);
    }

    private static string? Check(AiJsonResponse response, out ValidatedVision? validated)
    {
        validated = null;
        if (response.FinishReason != AiFinishReason.Completed)
        {
            return $"the model finished with {response.FinishReason}";
        }

        return FridgeVisionResultValidator.TryValidate(response.Json, out validated, out var error) ? null : error;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fridge vision failed, provider error (HTTP {StatusCode}): {Reason}")]
    private static partial void LogProviderFailure(ILogger logger, int? statusCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fridge vision answer unusable ({Reason}); retrying once on the vision fallback model")]
    private static partial void LogRetryOnFallback(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fridge vision failed: no usable answer ({Reason})")]
    private static partial void LogUnusable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fridge vision on {Model} (fallback {FromFallback}): {ItemCount} items kept, {Dropped} dropped, quality {Quality}, {ElapsedMs:0} ms")]
    private static partial void LogDetected(ILogger logger, string model, bool fromFallback, int itemCount, int dropped, ScanImageQuality quality, double elapsedMs);
}
