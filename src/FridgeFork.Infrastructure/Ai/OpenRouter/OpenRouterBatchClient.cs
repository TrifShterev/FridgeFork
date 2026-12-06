using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// The real <see cref="IAiBatchClient"/> over OpenRouter's Batch API (<c>POST /batches</c>, <c>GET /batches/{id}</c>,
/// <c>DELETE /batches/{id}</c>). The model, fallback and limits come from the batch feature's route (<c>bulk-translate</c> or <c>bulk-shop-hints</c>; seeded from
/// <c>Ai:OpenRouter:BulkModel</c> and <c>BulkFallbackModel</c>). The batch endpoint takes the model slug exactly as configured
/// (e.g. <c>openai/gpt-6-luna-pro:batch</c>), <c>endpoint</c> <c>/v1/chat/completions</c> and the only completion window, <c>24h</c>.
/// <list type="bullet">
/// <item>The key is sent only in the <c>Authorization</c> header, which is redacted from HttpClient logs. It is never logged.</item>
/// <item>Submit goes through its own HTTP pipeline that retries only 429, so a lost response cannot create a second billed batch.
/// Reads and deletes use the normal transient retry.</item>
/// <item>A disabled batch feature or the kill switch throws <see cref="AiFeatureUnavailableException"/> (no fallback).</item>
/// <item>Fallback (once, on the route's fallback model, with a warning): if the batch cannot be submitted, its requests are answered one by
/// one with synchronous calls. If a batch fails, expires or is cancelled, or an item fails or breaks the schema, the same is done
/// for those requests. The rerun needs the original requests, which are remembered in memory, so it works only in the process
/// that submitted the batch; after a restart the caller sees a failed batch and resubmits.</item>
/// <item>Results are returned as untrusted text; Application validates them. Token counts and the batch cost are logged on completion and
/// recorded as one usage row per batch (a failed submit and every fallback call are recorded too; best effort).</item>
/// </list>
/// </summary>
public sealed partial class OpenRouterBatchClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    OpenRouterClient syncClient,
    ILogger<OpenRouterBatchClient> logger,
    IAiRouteProvider? routeProvider = null,
    AiUsageSink? usageSink = null,
    TimeProvider? timeProvider = null) : IAiBatchClient
{
    private readonly IAiRouteProvider _routes = routeProvider ?? new StaticAiRouteProvider(options);
    private readonly AiUsageSink _usage = usageSink ?? AiUsageSink.None;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>A batch whose requests are remembered, with the batch feature it was submitted for.</summary>
    private sealed record SubmittedBatch(string FeatureKey, IReadOnlyList<AiBatchRequestItem> Requests);

    public const string SubmitHttpClientName = "FridgeFork.OpenRouter.BatchSubmit";

    /// <summary>Remembered submits, so a failed batch or failed items can be rerun on the fallback model. In memory only.</summary>
    private const int MaxRememberedBatches = 32;

    private readonly ConcurrentDictionary<string, SubmittedBatch> _submitted = new(StringComparer.Ordinal);

    /// <summary>Batches whose completion row was already recorded in this process (a result can be read more than once).</summary>
    private readonly ConcurrentDictionary<string, bool> _recorded = new(StringComparer.Ordinal);

    /// <summary>
    /// Answers produced by the fallback model, one request at a time, for a batch that failed (kept under the failed
    /// batch's id) or that could not be submitted (a <c>fallback_</c> id). In memory only: after a restart such an id is
    /// unknown, the caller sees a failed batch, and it resubmits.
    /// </summary>
    private readonly ConcurrentDictionary<string, AiBatchResults> _fallbackResults = new(StringComparer.Ordinal);

    public Task<string> SubmitAsync(IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        // No feature key given: the batch feature follows the requests' task (shop hints, otherwise translation and classification).
        return SubmitAsync(
            requests.Count > 0 ? AiFeatureCatalog.BatchFeatureForTask(requests[0].Request.Task) : AiFeatureKeys.BulkTranslate,
            requests,
            cancellationToken);
    }

    public async Task<string> SubmitAsync(string featureKey, IReadOnlyList<AiBatchRequestItem> requests, CancellationToken cancellationToken = default)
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
        var route = await _routes.GetBatchRouteAsync(featureKey, cancellationToken);
        await EnsureAvailableAsync(route, requests.Count);

        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Post,
            OpenRouterHttp.Resolve(router.BaseUrl, "batches"),
            router.ApiKey!,
            OpenRouterRequestBuilder.Serialize(OpenRouterRequestBuilder.BuildBatchSubmit(requests, route)));
        OpenRouterHttp.ApplyRoute(message, route);

        string batchId;
        var started = _time.GetTimestamp();
        try
        {
            var body = await SendAsync(SubmitHttpClientName, message, "submit", cancellationToken);
            batchId = ReadId(body);
        }
        catch (AiClientException ex) when (CanFallBack(route, ex) && !cancellationToken.IsCancellationRequested)
        {
            // The batch path itself failed: answer the requests one by one on the fallback model instead.
            await _usage.RecordAsync(SubmitFailureRow(route, requests.Count, ex, started));
            AiModelFallback.LogBatchFallback(logger, "submit", route.Primary.Slug, route.Fallback!.Slug, requests.Count, ex.Message);
            var fallbackId = "fallback_" + Guid.NewGuid().ToString("N");
            _fallbackResults[fallbackId] = await RunOnFallbackAsync(route, requests, cancellationToken);
            return fallbackId;
        }
        catch (AiClientException ex)
        {
            await _usage.RecordAsync(SubmitFailureRow(route, requests.Count, ex, started));
            throw;
        }

        Remember(batchId, featureKey, requests);
        LogSubmitted(logger, batchId, route.Primary.Slug, requests.Count);
        return batchId;
    }

    public async Task<AiBatchStatus> GetStatusAsync(string batchId, CancellationToken cancellationToken = default)
    {
        if (_fallbackResults.TryGetValue(batchId, out var stored))
        {
            return CompletedStatus(batchId, stored);
        }

        var parsed = await GetBatchAsync(batchId, cancellationToken);
        var failedState = parsed.Status.State is AiBatchState.Failed or AiBatchState.Expired or AiBatchState.Cancelled;
        if (failedState)
        {
            var featureKey = _submitted.TryGetValue(batchId, out var known) ? known.FeatureKey : AiFeatureKeys.BulkTranslate;
            var route = await _routes.GetBatchRouteAsync(featureKey, cancellationToken);
            await RecordCompletionAsync(batchId, route, parsed, parsed.Status.Total, parsed.Status.Total);
            if (route.Fallback is not null && _submitted.TryGetValue(batchId, out var submitted))
            {
                AiModelFallback.LogBatchFallback(
                    logger,
                    "run (" + parsed.Status.State + ")",
                    route.Primary.Slug,
                    route.Fallback.Slug,
                    submitted.Requests.Count,
                    parsed.Status.Error ?? "the batch did not complete");
                var rerun = await RunOnFallbackAsync(route, submitted.Requests, cancellationToken);
                _fallbackResults[batchId] = rerun;
                return CompletedStatus(batchId, rerun);
            }
        }

        return parsed.Status;
    }

    public async Task<AiBatchResults> GetResultsAsync(string batchId, CancellationToken cancellationToken = default)
    {
        if (_fallbackResults.TryGetValue(batchId, out var stored))
        {
            return stored;
        }

        var parsed = await GetBatchAsync(batchId, cancellationToken);
        if (parsed.Results is not { } results)
        {
            throw new AiClientException($"The OpenRouter batch {batchId} is not completed (state {parsed.Status.State}).");
        }

        LogCompleted(logger, batchId, parsed.Status.Total, parsed.Status.Failed, results.Usage.InputTokens, results.Usage.OutputTokens, parsed.Cost ?? 0m);
        var featureKey = _submitted.TryGetValue(batchId, out var known) ? known.FeatureKey : AiFeatureKeys.BulkTranslate;
        var route = await _routes.GetBatchRouteAsync(featureKey, cancellationToken);
        await RecordCompletionAsync(batchId, route, parsed, results.Items.Count, results.Items.Count(item => item.Response is null));
        return await RerunBadItemsAsync(batchId, route, results, cancellationToken);
    }

    public async Task DeleteAsync(string batchId, CancellationToken cancellationToken = default)
    {
        _submitted.TryRemove(batchId, out _);
        _fallbackResults.TryRemove(batchId, out _);
        if (batchId.StartsWith("fallback_", StringComparison.Ordinal))
        {
            return;
        }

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

    private static bool CanFallBack(AiRoute route, AiClientException exception) =>
        AiModelFallback.ShouldFallBack(exception) && route.Fallback is not null;

    private void Remember(string batchId, string featureKey, IReadOnlyList<AiBatchRequestItem> requests)
    {
        if (_submitted.Count >= MaxRememberedBatches && _submitted.Keys.FirstOrDefault() is { } oldest)
        {
            _submitted.TryRemove(oldest, out _);
        }

        _submitted[batchId] = new SubmittedBatch(featureKey, requests);
    }

    private static AiBatchStatus CompletedStatus(string batchId, AiBatchResults results)
    {
        var failed = results.Items.Count(item => item.Response is null);
        return new AiBatchStatus(batchId, AiBatchState.Completed, results.Items.Count, results.Items.Count - failed, failed, null);
    }

    /// <summary>A disabled batch feature or the kill switch stops the submit before anything is sent (and is recorded).</summary>
    private async Task EnsureAvailableAsync(AiRoute route, int itemCount)
    {
        if (route.IsAvailable)
        {
            return;
        }

        await _usage.RecordAsync(new AiCallRecord(
            _time.GetUtcNow(), route.FeatureKey, AiExecutionMode.Batch, AiCallTier.Primary, route.Primary.Slug, null, AiCallOutcome.Disabled,
            null, 0, 0, 0, 0, 0m, false, 0, null, itemCount, _usage.Source));
        throw new AiFeatureUnavailableException(
            route.AiEnabled
                ? $"The AI feature '{route.FeatureKey}' is switched off."
                : "AI is switched off (the global AI kill switch).")
        {
            FeatureKey = route.AiEnabled ? route.FeatureKey : null,
        };
    }

    private AiCallRecord SubmitFailureRow(AiRoute route, int itemCount, AiClientException exception, long started) => new(
        _time.GetUtcNow(),
        route.FeatureKey,
        AiExecutionMode.Batch,
        AiCallTier.Primary,
        route.Primary.Slug,
        null,
        AiUsageSink.OutcomeOf(exception),
        exception.StatusCode,
        0,
        0,
        0,
        0,
        0m,
        false,
        (int)Math.Min(int.MaxValue, _time.GetElapsedTime(started).TotalMilliseconds),
        null,
        itemCount,
        _usage.Source);

    /// <summary>
    /// Records one aggregated row when a batch ends (read results, or a failed, expired or cancelled state): items, tokens and cost.
    /// The cost is the batch's reported cost; when it is missing it is estimated from the model's stored prices (flagged).
    /// </summary>
    private async Task RecordCompletionAsync(string batchId, AiRoute route, OpenRouterParsedBatch parsed, int itemCount, int failedItems)
    {
        if (!_recorded.TryAdd(batchId, true))
        {
            return;
        }

        var usage = parsed.Results?.Usage ?? AiUsage.Zero;
        var cost = parsed.Cost ?? usage.CostUsd;
        var estimated = false;
        if (cost is null
            && usage.Calls > 0
            && AiCostEstimator.Estimate(usage.InputTokens, usage.OutputTokens, route.Primary.PromptPricePerMillionUsd, route.Primary.CompletionPricePerMillionUsd, route.Primary.RequestPriceUsd, usage.Calls) is { } estimate)
        {
            cost = estimate;
            estimated = true;
        }

        await _usage.RecordBatchAsync(new AiBatchCompletionRecord(
            _time.GetUtcNow(),
            route.FeatureKey,
            route.Primary.Slug,
            batchId,
            itemCount,
            failedItems,
            usage.InputTokens,
            usage.OutputTokens,
            parsed.ReasoningTokens,
            parsed.CachedTokens,
            cost ?? 0m,
            estimated,
            _usage.Source));
    }

    /// <summary>
    /// Sends each request as its own synchronous call on the route's fallback model. A failed request becomes a failed item.
    /// Each call uses the request task's own synchronous parameters (timeouts, token cap), only the model comes from the batch route.
    /// </summary>
    private async Task<AiBatchResults> RunOnFallbackAsync(
        AiRoute batchRoute,
        IReadOnlyList<AiBatchRequestItem> requests,
        CancellationToken cancellationToken)
    {
        var fallback = batchRoute.Fallback ?? throw new InvalidOperationException("No batch fallback model is configured.");
        var items = new List<AiBatchItemResult>(requests.Count);
        var usage = AiUsage.Zero;
        foreach (var item in requests)
        {
            try
            {
                var syncRoute = await _routes.GetRouteAsync(item.Request.Task, cancellationToken);
                var route = syncRoute with { FeatureKey = batchRoute.FeatureKey, Mode = batchRoute.Mode, Enabled = true, AiEnabled = batchRoute.AiEnabled };
                var response = await syncClient.SendRecordedAsync(item.Request, route, fallback, AiCallTier.Fallback, cancellationToken);
                items.Add(new AiBatchItemResult(item.CustomId, response, null));
                usage += response.Usage;
            }
            catch (AiClientException ex) when (AiModelFallback.ShouldFallBack(ex) && !cancellationToken.IsCancellationRequested)
            {
                items.Add(new AiBatchItemResult(item.CustomId, null, ex.Message));
            }
        }

        return new AiBatchResults(items, usage);
    }

    /// <summary>
    /// Reruns the items of a completed batch that failed, or whose answer fails the schema or length bounds, on the fallback
    /// model. It needs the original requests, which are known only in the process that submitted the batch.
    /// </summary>
    private async Task<AiBatchResults> RerunBadItemsAsync(string batchId, AiRoute route, AiBatchResults results, CancellationToken cancellationToken)
    {
        if (route.Fallback is null || !_submitted.TryGetValue(batchId, out var submitted))
        {
            return results;
        }

        var requestsById = submitted.Requests.ToDictionary(request => request.CustomId, StringComparer.Ordinal);
        var bad = new List<AiBatchRequestItem>();
        var reasons = new List<string>();
        foreach (var item in results.Items)
        {
            if (!requestsById.TryGetValue(item.CustomId, out var request))
            {
                continue;
            }

            var problem = item.Response is null
                ? item.Error ?? "the request failed"
                : AiModelFallback.Problem(item.Response, request.Request.ResponseSchema);
            if (problem is not null)
            {
                bad.Add(request);
                reasons.Add(problem);
            }
        }

        if (bad.Count == 0)
        {
            return results;
        }

        AiModelFallback.LogBatchFallback(logger, "items", route.Primary.Slug, route.Fallback.Slug, bad.Count, reasons[0]);
        var rerun = await RunOnFallbackAsync(route, bad, cancellationToken);
        var rerunById = rerun.Items.ToDictionary(item => item.CustomId, StringComparer.Ordinal);
        var merged = results.Items
            .Select(item => rerunById.TryGetValue(item.CustomId, out var replacement) ? replacement : item)
            .ToArray();
        var mergedResults = new AiBatchResults(merged, results.Usage + rerun.Usage);
        _fallbackResults[batchId] = mergedResults;
        return mergedResults;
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
