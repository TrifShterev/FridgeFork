using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>A parsed chat-completion envelope.</summary>
public sealed record OpenRouterParsedCompletion(
    AiJsonResponse Response,
    string? RawFinishReason,
    int PromptTokens,
    int CompletionTokens,
    int ReasoningTokens,
    int CachedTokens,
    decimal? Cost,
    string? Model);

/// <summary>A parsed <c>GET /batches/{id}</c> envelope.</summary>
public sealed record OpenRouterParsedBatch(
    AiBatchStatus Status,
    string? RawStatus,
    bool ResultsReady,
    AiBatchResults? Results,
    decimal? Cost,
    long ReasoningTokens = 0,
    long CachedTokens = 0);

/// <summary>
/// Reads OpenRouter's response envelopes. Envelopes are read leniently (the provider adds fields over time); the model's
/// text inside is returned as-is, and Application parses it strictly.
/// </summary>
public static class OpenRouterResponseParser
{
    private const int MaxErrorMessageLength = 500;

    private static readonly JsonSerializerOptions EnvelopeOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Parses a 2xx chat-completion body. Throws <see cref="AiClientException"/> when it is not a valid envelope.</summary>
    public static OpenRouterParsedCompletion ParseCompletion(string body)
    {
        ChatEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ChatEnvelope>(body, EnvelopeOptions);
        }
        catch (JsonException ex)
        {
            throw new AiClientException("OpenRouter returned a response that is not valid JSON.", ex);
        }

        return FromEnvelope(envelope);
    }

    private static OpenRouterParsedCompletion FromEnvelope(ChatEnvelope? envelope)
    {
        if (envelope is null)
        {
            throw new AiClientException("OpenRouter returned an empty response.");
        }

        // OpenRouter can answer 200 with an error object (for example when the upstream provider fails mid-request).
        if (envelope.Error is { } error)
        {
            throw new AiClientException($"OpenRouter returned an error ({error.Code?.ToString() ?? "unknown"}): {Truncate(error.Message)}");
        }

        var usage = envelope.Usage ?? new UsageEnvelope();
        var choice = envelope.Choices?.FirstOrDefault();
        var text = StripCodeFence(choice?.Message?.Content ?? string.Empty);
        var reasoningTokens = usage.CompletionTokensDetails?.ReasoningTokens ?? 0;

        // completion_tokens already includes reasoning tokens, which are billed as output.
        var aiUsage = new AiUsage(1, usage.PromptTokens, usage.CompletionTokens, usage.Cost);
        return new OpenRouterParsedCompletion(
            new AiJsonResponse(text, MapFinishReason(choice?.FinishReason), aiUsage, false, envelope.Model),
            choice?.FinishReason,
            usage.PromptTokens,
            usage.CompletionTokens,
            reasoningTokens,
            usage.PromptTokensDetails?.CachedTokens ?? 0,
            usage.Cost,
            envelope.Model);
    }

    public static AiFinishReason MapFinishReason(string? finishReason) => finishReason switch
    {
        "stop" => AiFinishReason.Completed,
        "length" => AiFinishReason.Truncated,
        "content_filter" => AiFinishReason.Blocked,
        _ => AiFinishReason.Other,
    };

    /// <summary>Parses a 2xx batch body (status, and results when present). Throws <see cref="AiClientException"/> on a bad envelope.</summary>
    public static OpenRouterParsedBatch ParseBatch(string body, string batchId)
    {
        BatchEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<BatchEnvelope>(body, EnvelopeOptions);
        }
        catch (JsonException ex)
        {
            throw new AiClientException("OpenRouter returned a batch response that is not valid JSON.", ex);
        }

        if (envelope is null)
        {
            throw new AiClientException("OpenRouter returned an empty batch response.");
        }

        var state = MapBatchState(envelope.Status);
        var counts = envelope.RequestCounts ?? new RequestCountsEnvelope();
        var status = new AiBatchStatus(batchId, state, counts.Total, counts.Completed, counts.Failed, Truncate(envelope.Error?.Message));

        // A completed batch can briefly show no results yet: the caller keeps polling.
        var ready = state == AiBatchState.Completed && envelope.Results is not null;
        if (state == AiBatchState.Completed && !ready)
        {
            status = status with { State = AiBatchState.Pending };
        }

        AiBatchResults? results = null;
        if (ready)
        {
            var items = new List<AiBatchItemResult>(envelope.Results!.Count);
            foreach (var entry in envelope.Results)
            {
                if (string.IsNullOrEmpty(entry.CustomId))
                {
                    continue;
                }

                items.Add(ToItem(entry));
            }

            var usage = envelope.Usage ?? new UsageEnvelope();
            // The batch cost is carried through (it used to be dropped here), so callers and the usage log see it.
            results = new AiBatchResults(items, new AiUsage(items.Count, usage.PromptTokens, usage.CompletionTokens, usage.Cost));
        }

        return new OpenRouterParsedBatch(
            status,
            envelope.Status,
            ready,
            results,
            envelope.Usage?.Cost,
            envelope.Usage?.CompletionTokensDetails?.ReasoningTokens ?? 0,
            envelope.Usage?.PromptTokensDetails?.CachedTokens ?? 0);
    }

    public static AiBatchState MapBatchState(string? status) => status switch
    {
        "completed" => AiBatchState.Completed,
        "failed" => AiBatchState.Failed,
        "expired" => AiBatchState.Expired,
        "cancelled" => AiBatchState.Cancelled,
        _ => AiBatchState.Pending,
    };

    /// <summary>Reads <c>error.message</c> from an error body (truncated). Never throws.</summary>
    public static string? ParseErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return Truncate(message.GetString());
            }
        }
        catch (JsonException)
        {
            // Not JSON: no message.
        }

        return null;
    }

    private static AiBatchItemResult ToItem(BatchResultEntry entry)
    {
        if (entry.Error is { } error)
        {
            return new AiBatchItemResult(entry.CustomId!, null, Truncate(error.Message) ?? "The request failed.");
        }

        if (entry.Response is { Body: { } body } response)
        {
            if (response.StatusCode is int code and not 200)
            {
                return new AiBatchItemResult(entry.CustomId!, null, $"The request returned HTTP {code}.");
            }

            try
            {
                var parsed = FromEnvelope(body.Deserialize<ChatEnvelope>(EnvelopeOptions));
                return new AiBatchItemResult(entry.CustomId!, parsed.Response, null);
            }
            catch (Exception ex) when (ex is AiClientException or JsonException)
            {
                return new AiBatchItemResult(entry.CustomId!, null, ex.Message);
            }
        }

        return new AiBatchItemResult(entry.CustomId!, null, "The result has neither a response nor an error.");
    }

    /// <summary>Some JSON-mode models wrap the object in a Markdown code fence. Remove exactly one whole-answer fence.</summary>
    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal) || !trimmed.EndsWith("```", StringComparison.Ordinal) || trimmed.Length < 6)
        {
            return text;
        }

        var inner = trimmed[3..^3];
        var firstLine = inner.IndexOf('\n', StringComparison.Ordinal);
        if (firstLine < 0)
        {
            return text;
        }

        var tag = inner[..firstLine].Trim();
        return tag.Length == 0 || tag.Equals("json", StringComparison.OrdinalIgnoreCase)
            ?inner[(firstLine + 1)..].Trim()
            : text;
    }

    private static string? Truncate(string? text) =>
        text is null || text.Length <= MaxErrorMessageLength ? text : string.Concat(text.AsSpan(0, MaxErrorMessageLength), "...");

    private sealed class ChatEnvelope
    {
        public List<ChoiceEnvelope>? Choices { get; set; }

        public UsageEnvelope? Usage { get; set; }

        public string? Model { get; set; }

        public ErrorEnvelope? Error { get; set; }
    }

    private sealed class ChoiceEnvelope
    {
        public MessageEnvelope? Message { get; set; }

        public string? FinishReason { get; set; }
    }

    private sealed class MessageEnvelope
    {
        public string? Content { get; set; }
    }

    private sealed class UsageEnvelope
    {
        public int PromptTokens { get; set; }

        public int CompletionTokens { get; set; }

        public decimal? Cost { get; set; }

        public CompletionDetails? CompletionTokensDetails { get; set; }

        public PromptDetails? PromptTokensDetails { get; set; }
    }

    private sealed class CompletionDetails
    {
        public int? ReasoningTokens { get; set; }
    }

    private sealed class PromptDetails
    {
        public int? CachedTokens { get; set; }
    }

    private sealed class ErrorEnvelope
    {
        public JsonElement? Code { get; set; }

        public string? Message { get; set; }
    }

    private sealed class BatchEnvelope
    {
        public string? Status { get; set; }

        public RequestCountsEnvelope? RequestCounts { get; set; }

        public UsageEnvelope? Usage { get; set; }

        public List<BatchResultEntry>? Results { get; set; }

        public ErrorEnvelope? Error { get; set; }
    }

    private sealed class RequestCountsEnvelope
    {
        public int Total { get; set; }

        public int Completed { get; set; }

        public int Failed { get; set; }
    }

    private sealed class BatchResultEntry
    {
        public string? CustomId { get; set; }

        public BatchResponseEnvelope? Response { get; set; }

        public ErrorEnvelope? Error { get; set; }
    }

    private sealed class BatchResponseEnvelope
    {
        public int? StatusCode { get; set; }

        public JsonElement? Body { get; set; }
    }
}
