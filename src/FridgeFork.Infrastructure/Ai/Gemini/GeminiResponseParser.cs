using System.Globalization;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Infrastructure.Ai.Gemini;

/// <summary>A parsed <c>generateContent</c> envelope. Token counts come from <c>usageMetadata</c>.</summary>
public sealed record GeminiParsedResponse(
    AiJsonResponse Response,
    string? RawFinishReason,
    string? BlockReason,
    int PromptTokens,
    int CandidateTokens,
    int ThoughtsTokens,
    int CachedTokens,
    int TotalTokens,
    string? ModelVersion);

/// <summary>
/// Reads Gemini's response envelope. The envelope is read leniently, because the provider adds fields over time.
/// The model's text inside it is returned as-is, and Application parses it strictly.
/// </summary>
public static class GeminiResponseParser
{
    private const int MaxErrorMessageLength = 500;

    private static readonly JsonSerializerOptions EnvelopeOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Parses a 2xx body. Throws <see cref="AiClientException"/> when it is not a valid envelope.</summary>
    public static GeminiParsedResponse Parse(string body)
    {
        GeminiEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<GeminiEnvelope>(body, EnvelopeOptions);
        }
        catch (JsonException ex)
        {
            throw new AiClientException("Gemini returned a response that is not valid JSON.", ex);
        }

        if (envelope is null)
        {
            throw new AiClientException("Gemini returned an empty response.");
        }

        var usage = envelope.UsageMetadata ?? new GeminiUsageMetadata();
        var candidate = envelope.Candidates?.FirstOrDefault();
        var blockReason = envelope.PromptFeedback?.BlockReason;

        var text = new StringBuilder();
        foreach (var part in candidate?.Content?.Parts ?? [])
        {
            if (part.Thought != true && part.Text is not null)
            {
                text.Append(part.Text);
            }
        }

        var finish = blockReason is not null ? AiFinishReason.Blocked : MapFinishReason(candidate?.FinishReason);
        var aiUsage = new AiUsage(1, usage.PromptTokenCount, (long)usage.CandidatesTokenCount + usage.ThoughtsTokenCount);

        return new GeminiParsedResponse(
            new AiJsonResponse(text.ToString(), finish, aiUsage),
            candidate?.FinishReason,
            blockReason,
            usage.PromptTokenCount,
            usage.CandidatesTokenCount,
            usage.ThoughtsTokenCount,
            usage.CachedContentTokenCount,
            usage.TotalTokenCount,
            envelope.ModelVersion);
    }

    public static AiFinishReason MapFinishReason(string? finishReason) => finishReason switch
    {
        "STOP" => AiFinishReason.Completed,
        "MAX_TOKENS" => AiFinishReason.Truncated,
        "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "IMAGE_SAFETY" or "LANGUAGE" => AiFinishReason.Blocked,
        _ => AiFinishReason.Other,
    };

    /// <summary>Reads <c>error.status</c> and <c>error.message</c> from an error body (the message is truncated). Never throws.</summary>
    public static (string? Status, string? Message) ParseError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object)
            {
                var status = error.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                return (status, Truncate(message));
            }
        }
        catch (JsonException)
        {
            // Not JSON: fall through to "unknown".
        }

        return (null, null);
    }

    /// <summary>
    /// Reads the <c>google.rpc.RetryInfo</c> delay (e.g. <c>"17s"</c> or <c>"0.5s"</c>) from a 429 body, or returns
    /// null. Never throws.
    /// </summary>
    public static TimeSpan? ParseRetryDelay(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("details", out var details)
                || details.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var detail in details.EnumerateArray())
            {
                if (detail.ValueKind == JsonValueKind.Object
                    && detail.TryGetProperty("retryDelay", out var delay)
                    && delay.ValueKind == JsonValueKind.String
                    && delay.GetString() is { } text
                    && text.EndsWith('s')
                    && double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                    && seconds is >= 0 and < 86_400)
                {
                    return TimeSpan.FromSeconds(seconds);
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: no server-sent delay.
        }

        return null;
    }

    private static string? Truncate(string? text) =>
        text is null || text.Length <= MaxErrorMessageLength ? text : string.Concat(text.AsSpan(0, MaxErrorMessageLength), "...");

    private sealed class GeminiEnvelope
    {
        public List<GeminiCandidate>? Candidates { get; set; }

        public GeminiPromptFeedback? PromptFeedback { get; set; }

        public GeminiUsageMetadata? UsageMetadata { get; set; }

        public string? ModelVersion { get; set; }
    }

    private sealed class GeminiCandidate
    {
        public GeminiContent? Content { get; set; }

        public string? FinishReason { get; set; }
    }

    private sealed class GeminiContent
    {
        public List<GeminiPart>? Parts { get; set; }
    }

    private sealed class GeminiPart
    {
        public string? Text { get; set; }

        public bool? Thought { get; set; }
    }

    private sealed class GeminiPromptFeedback
    {
        public string? BlockReason { get; set; }
    }

    private sealed class GeminiUsageMetadata
    {
        public int PromptTokenCount { get; set; }

        public int CandidatesTokenCount { get; set; }

        public int ThoughtsTokenCount { get; set; }

        public int CachedContentTokenCount { get; set; }

        public int TotalTokenCount { get; set; }
    }
}
