using System.Net;
using System.Text.Json;
using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// The real <see cref="IAiBatchClient"/> over OpenRouter's Batch API (<c>POST /batches</c>, <c>GET /batches/{id}</c>,
/// <c>DELETE /batches/{id}</c>). The batch endpoint takes the model slug exactly as configured (<c>Ai:OpenRouter:BulkModel</c>,
/// including the required <c>:batch</c> suffix), <c>endpoint</c> <c>/v1/chat/completions</c> and the only completion window, <c>24h</c>.
/// <list type="bullet">
/// <item>The key is sent only in the <c>Authorization</c> header, which is redacted from HttpClient logs. It is never logged.</item>
/// <item>Submit goes through its own HTTP pipeline that retries only 429, so a lost response cannot create a second billed batch.
/// Reads and deletes use the normal transient retry.</item>
/// <item>Results are returned as untrusted text; Application validates them. Token counts and the batch cost are logged on completion.</item>
/// </list>
/// </summary>
public sealed partial class OpenRouterBatchClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    ILogger<OpenRouterBatchClient> logger) : IAiBatchClient
{
    public const string SubmitHttpClientName = "FridgeFork.OpenRouter.BatchSubmit";

    public async Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            throw new ArgumentException("A batch needs at least one request.", nameof(requests));
        }

        if (requests.Select(request => request.CustomId).Distinct(StringComparer.Ordinal).Count() != requests.Count)
        {
            throw new ArgumentException("Every request in a batch needs a unique custom id.", nameof(requests));
        }

        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);
        var router = ai.OpenRouter;

        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Post,
            OpenRouterHttp.Resolve(router.BaseUrl, "batches"),
            router.ApiKey!,
            OpenRouterRequestBuilder.Serialize(OpenRouterRequestBuilder.BuildBatchSubmit(requests, router)));

        var body = await SendAsync(SubmitHttpClientName, message, "submit", cancellationToken);
        var batchId = ReadId(body);
        LogSubmitted(logger, batchId, router.EffectiveBulkModel, requests.Count);
        return batchId;
    }

    public async Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default)
    {
        var parsed = await GetBatchAsync(batchId, cancellationToken);
        return parsed.Status;
    }

    public async Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default)
    {
        var parsed = await GetBatchAsync(batchId, cancellationToken);
        if (parsed.Results is not { } results)
        {
            throw new AiClientException($"The OpenRouter batch {batchId} is not completed (state {parsed.Status.State}).");
        }

        LogCompleted(logger, batchId, parsed.Status.Total, parsed.Status.Failed, results.Usage.InputTokens, results.Usage.OutputTokens, parsed.Cost ?? 0m);
        return results;
    }

    public async Task DeleteAsync(string batchId, CancellationToken cancellationToken = default)
    {
        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);
        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Delete,
            OpenRouterHttp.Resolve(ai.OpenRouter.BaseUrl, "batches/" + OpenRouterHttp.RequireBatchId(batchId)),
            ai.OpenRouter.ApiKey!);

        // A batch that is already gone (404/410) counts as deleted.
        try
        {
            await SendAsync(OpenRouterClient.HttpClientName, message, "delete", cancellationToken);
        }
        catch (AiClientException ex) when (ex.StatusCode is 404 or 410)
        {
            // Nothing left to delete.
        }

        LogDeleted(logger, batchId);
    }

    private async Task<OpenRouterParsedBatch> GetBatchAsync(string batchId, CancellationToken cancellationToken)
    {
        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);
        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Get,
            OpenRouterHttp.Resolve(ai.OpenRouter.BaseUrl, "batches/" + OpenRouterHttp.RequireBatchId(batchId)),
            ai.OpenRouter.ApiKey!);

        var body = await SendAsync(OpenRouterClient.HttpClientName, message, "status", cancellationToken);
        return OpenRouterResponseParser.ParseBatch(body, batchId);
    }

    private async Task<string> SendAsync(string clientName, HttpRequestMessage message, string operation, CancellationToken cancellationToken)
    {
        var http = httpClientFactory.CreateClient(clientName);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException)
        {
            LogTransportFailure(logger, operation, ex.GetType().Name);
            throw new AiClientException($"The OpenRouter batch {operation} request failed.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var errorMessage = OpenRouterResponseParser.ParseErrorMessage(body);
                var code = (int)response.StatusCode;
                LogHttpFailure(logger, operation, code, errorMessage ?? string.Empty);
                var hint = response.StatusCode switch
                {
                    HttpStatusCode.PaymentRequired => " (not enough OpenRouter credits)",
                    HttpStatusCode.Gone => " (the batch was deleted or is older than 30 days)",
                    HttpStatusCode.RequestEntityTooLarge => " (too many requests or too large: submit a smaller batch)",
                    _ => string.Empty,
                };
                throw new AiClientException($"OpenRouter returned HTTP {code} on batch {operation}{hint}: {errorMessage}") { StatusCode = code };
            }

            return body;
        }
    }

    private static string ReadId(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String
                && id.GetString() is { } value)
            {
                return OpenRouterHttp.RequireBatchId(value);
            }
        }
        catch (JsonException ex)
        {
            throw new AiClientException("OpenRouter returned a batch response that is not valid JSON.", ex);
        }
        catch (ArgumentException ex)
        {
            throw new AiClientException("OpenRouter returned a batch id in an unexpected format.", ex);
        }

        throw new AiClientException("OpenRouter accepted the batch but returned no batch id.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenRouter batch {BatchId} submitted: model {Model}, {RequestCount} requests")]
    private static partial void LogSubmitted(ILogger logger, string batchId, string model, int requestCount);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "OpenRouter batch {BatchId} results read: {Total} requests ({Failed} failed), {PromptTokens} prompt and {OutputTokens} output tokens, cost {Cost}")]
    private static partial void LogCompleted(ILogger logger, string batchId, int total, int failed, long promptTokens, long outputTokens, decimal cost);

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenRouter batch {BatchId} deleted")]
    private static partial void LogDeleted(ILogger logger, string batchId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenRouter batch {Operation} failed: HTTP {StatusCode}: {ErrorMessage}")]
    private static partial void LogHttpFailure(ILogger logger, string operation, int statusCode, string errorMessage);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenRouter batch {Operation} failed after retries: {ExceptionType}")]
    private static partial void LogTransportFailure(ILogger logger, string operation, string exceptionType);
}
