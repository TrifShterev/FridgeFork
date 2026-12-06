using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// The real synchronous client (OpenRouter <c>chat/completions</c>, strict structured output) for <see cref="IStructuredAiClient"/>.
/// It is, with <see cref="OpenRouterBatchClient"/>, the only code in FridgeFork that calls OpenRouter.
/// <list type="bullet">
/// <item>The model ids, timeouts, retries and request flags come from the feature's route (<see cref="IAiRouteProvider"/>: the managed
/// configuration, seeded from <c>Ai:OpenRouter</c>); a client built without a router resolves them from the options, as before routing existed.
/// A failed or invalid answer is retried once on the route's fallback model (see <see cref="AiModelFallback"/>).</item>
/// <item>A disabled feature, or the global kill switch, throws <see cref="AiFeatureUnavailableException"/> and sends nothing (no fallback).</item>
/// <item>The key comes from <c>Ai:OpenRouter:ApiKey</c>. It is sent only in the <c>Authorization</c> header, which is
/// redacted from HttpClient logs, and it is never logged or put in a URL.</item>
/// <item>Resilience: a total timeout, then retry, then a per-attempt timeout, then the request gate (pacing plus the daily cap). The timeouts and
/// the retry count are per request (set from the route). See <c>AddAi</c>.</item>
/// <item>Every model call logs its token counts and cost, and is recorded as one usage row (primary, fallback or test; best effort). No content is logged.</item>
/// </list>
/// It refuses to run unless <c>Ai:Provider</c> is explicitly OpenRouter and the key is set.
/// </summary>
public sealed partial class OpenRouterClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    TimeProvider timeProvider,
    ILogger<OpenRouterClient> logger,
    IAiRouteProvider? routeProvider = null,
    AiUsageSink? usageSink = null) : IStructuredAiClient
{
    public const string HttpClientName = "FridgeFork.OpenRouter";

    /// <summary>The same pipeline as the default client, kept for the user-recipe path (see <see cref="UserRecipeTimeoutOptions"/> for its defaults). Timeouts are per request.</summary>
    public const string UserRecipeHttpClientName = "FridgeFork.OpenRouter.UserRecipe";

    /// <summary>The same pipeline, kept for the vision path (see <see cref="VisionTimeoutOptions"/> for its defaults). Timeouts are per request.</summary>
    public const string VisionHttpClientName = "FridgeFork.OpenRouter.Vision";

    private readonly IAiRouteProvider _routes = routeProvider ?? new StaticAiRouteProvider(options);
    private readonly AiUsageSink _usage = usageSink ?? AiUsageSink.None;

    public async Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        OpenRouterHttp.EnsureConfigured(options.Value);

        // A model test: exactly the given model, no fallback, recorded as a test. The feature may be switched off (that is
        // what a test before enabling is for), but the kill switch still stops it.
        if (request.Tier == AiModelTier.Test)
        {
            var forced = request.ModelOverride ?? throw new ArgumentException("A test request needs a ModelOverride.", nameof(request));
            var testRoute = forced.FeatureKey is { } key
                ? await _routes.GetRouteAsync(key, cancellationToken)
                : await _routes.GetRouteAsync(request.Task, cancellationToken);
            await EnsureAvailableAsync(request, testRoute, AiCallTier.Test, requireEnabled: false, cancellationToken);
            return await SendRecordedAsync(
                request,
                testRoute,
                new AiRouteModel(null, forced.Slug, forced.SendsTemperature, forced.DisableReasoning),
                AiCallTier.Test,
                cancellationToken);
        }

        var route = await _routes.GetRouteAsync(request.Task, cancellationToken);
        await EnsureAvailableAsync(request, route, AiCallTier.Primary, requireEnabled: true, cancellationToken);
        var primary = route.Primary;
        var fallback = route.Fallback;

        // The caller asked for the fallback model itself (its own check of a valid primary answer failed): one call, no more fallback.
        if (request.Tier == AiModelTier.Fallback)
        {
            if (fallback is null || !AiModelFallback.HasFallback(primary.Slug, fallback.Slug))
            {
                throw new AiFallbackUnavailableException("No fallback model is configured for this task (AI Management: the feature's fallback model).");
            }

            return (await SendRecordedAsync(request, route, fallback, AiCallTier.Fallback, cancellationToken)) with { FromFallback = true };
        }

        Task<AiJsonResponse> Run(CancellationToken ct) => AiModelFallback.RunAsync(
            logger,
            request.Task,
            primary.Slug,
            fallback?.Slug,
            request.ResponseSchema,
            (model, token) => string.Equals(model, primary.Slug, StringComparison.OrdinalIgnoreCase)
                ? SendRecordedAsync(request, route, primary, AiCallTier.Primary, token)
                : SendRecordedAsync(request, route, fallback!, AiCallTier.Fallback, token),
            ct);

        // The user-facing paths (instant user-recipe translation, fridge vision) run inside the user's HTTP request:
        // one tight deadline covers primary plus fallback.
        return route.OverallBudget is { } budget
            ? await AiCallBudget.RunAsync(budget, "OpenRouter", cancellationToken, Run)
            : await Run(cancellationToken);
    }

    /// <summary>
    /// One synchronous model call on <paramref name="model"/> with the normal retries, no model fallback, recorded as one usage row of
    /// <paramref name="tier"/>. The batch client uses it to run requests one by one on the fallback model.
    /// </summary>
    internal async Task<AiJsonResponse> SendRecordedAsync(
        AiJsonRequest request,
        AiRoute route,
        AiRouteModel model,
        AiCallTier tier,
        CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        OpenRouterParsedCompletion parsed;
        try
        {
            parsed = await SendCoreAsync(request, route, model, cancellationToken);
        }
        catch (AiClientException ex)
        {
            await _usage.RecordAsync(Row(route, tier, model, request, AiUsageSink.OutcomeOf(ex), ex.StatusCode, null, started));
            throw;
        }

        var response = parsed.Response with { Model = model.Slug };
        await _usage.RecordAsync(Row(route, tier, model, request, AiUsageSink.OutcomeOf(response, request.ResponseSchema), null, parsed, started));
        return response;
    }

    private AiCallRecord Row(
        AiRoute route,
        AiCallTier tier,
        AiRouteModel model,
        AiJsonRequest request,
        AiCallOutcome outcome,
        int? httpStatus,
        OpenRouterParsedCompletion? parsed,
        long started)
    {
        var cost = parsed?.Cost;
        var estimated = false;
        if (parsed is not null && cost is null
            && AiCostEstimator.Estimate(parsed.PromptTokens, parsed.CompletionTokens, model.PromptPricePerMillionUsd, model.CompletionPricePerMillionUsd, model.RequestPriceUsd) is { } estimate)
        {
            cost = estimate;
            estimated = true;
        }

        return new AiCallRecord(
            timeProvider.GetUtcNow(),
            route.FeatureKey,
            tier == AiCallTier.Test ? AiExecutionMode.Sync : route.Mode,
            tier,
            model.Slug,
            parsed?.Model,
            outcome,
            httpStatus,
            parsed?.PromptTokens ?? 0,
            parsed?.CompletionTokens ?? 0,
            parsed?.ReasoningTokens ?? 0,
            parsed?.CachedTokens ?? 0,
            cost ?? 0m,
            estimated,
            (int)Math.Min(int.MaxValue, timeProvider.GetElapsedTime(started).TotalMilliseconds),
            null,
            1,
            _usage.Source);
    }

    private async Task EnsureAvailableAsync(AiJsonRequest request, AiRoute route, AiCallTier tier, bool requireEnabled, CancellationToken cancellationToken)
    {
        if (route.AiEnabled && (route.Enabled || !requireEnabled))
        {
            return;
        }

        await _usage.RecordAsync(new AiCallRecord(
            timeProvider.GetUtcNow(), route.FeatureKey, route.Mode, tier, route.Primary.Slug, null, AiCallOutcome.Disabled,
            null, 0, 0, 0, 0, 0m, false, 0, null, 1, _usage.Source));
        throw new AiFeatureUnavailableException(
            route.AiEnabled
                ? $"The AI feature '{route.FeatureKey}' is switched off."
                : "AI is switched off (the global AI kill switch).")
        {
            FeatureKey = route.AiEnabled ? route.FeatureKey : null,
        };
    }

    private async Task<OpenRouterParsedCompletion> SendCoreAsync(AiJsonRequest request, AiRoute route, AiRouteModel model, CancellationToken cancellationToken)
    {
        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);

        var router = ai.OpenRouter;
        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Post,
            OpenRouterHttp.Resolve(router.BaseUrl, "chat/completions"),
            router.ApiKey!,
            OpenRouterRequestBuilder.Serialize(OpenRouterRequestBuilder.BuildChat(request, route, model)));
        OpenRouterHttp.ApplyRoute(message, route);

        var started = timeProvider.GetTimestamp();
        var http = httpClientFactory.CreateClient(
            route.NeedsImage ? VisionHttpClientName
            : route.UserFacing ? UserRecipeHttpClientName
            : HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException)
        {
            LogTransportFailure(logger, request.Task, ex.GetType().Name);
            throw new AiClientException("The OpenRouter request failed after retries.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var elapsedMs = (long)timeProvider.GetElapsedTime(started).TotalMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                var errorMessage = OpenRouterResponseParser.ParseErrorMessage(body);
                var code = (int)response.StatusCode;
                LogHttpFailure(logger, request.Task, code, errorMessage ?? string.Empty, elapsedMs);
                throw new AiClientException($"OpenRouter returned HTTP {code}: {errorMessage}") { StatusCode = code };
            }

            var parsed = OpenRouterResponseParser.ParseCompletion(body);
            LogCall(
                logger,
                request.Task,
                model.Slug,
                parsed.Model ?? "unknown",
                parsed.PromptTokens,
                parsed.CompletionTokens,
                parsed.ReasoningTokens,
                parsed.CachedTokens,
                parsed.Cost ?? 0m,
                parsed.RawFinishReason ?? "none",
                elapsedMs);
            return parsed;
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "OpenRouter {Task} call to {Model} ({ServedModel}): {PromptTokens} prompt, {OutputTokens} output (of which {ReasoningTokens} reasoning), {CachedTokens} cached tokens; cost {Cost}; finish {FinishReason}; {ElapsedMs} ms")]
    private static partial void LogCall(
        ILogger logger,
        AiTask task,
        string model,
        string servedModel,
        int promptTokens,
        int outputTokens,
        int reasoningTokens,
        int cachedTokens,
        decimal cost,
        string finishReason,
        long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenRouter {Task} call failed: HTTP {StatusCode}: {ErrorMessage} ({ElapsedMs} ms)")]
    private static partial void LogHttpFailure(ILogger logger, AiTask task, int statusCode, string errorMessage, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenRouter {Task} call failed after retries: {ExceptionType}")]
    private static partial void LogTransportFailure(ILogger logger, AiTask task, string exceptionType);
}

/// <summary>Shared request plumbing for the two OpenRouter clients.</summary>
internal static partial class OpenRouterHttp
{
    public const string AuthorizationHeader = "Authorization";

    /// <summary>Per-request resilience settings, read by the pipeline built in AddAi (see AiServiceCollectionExtensions).</summary>
    public static readonly HttpRequestOptionsKey<TimeSpan> AttemptTimeoutKey = new("FridgeFork.Ai.AttemptTimeout");

    public static readonly HttpRequestOptionsKey<TimeSpan> CallTimeoutKey = new("FridgeFork.Ai.CallTimeout");

    public static readonly HttpRequestOptionsKey<int> RetriesKey = new("FridgeFork.Ai.Retries");

    /// <summary>Puts the route's attempt timeout, per-call timeout and retry count on the request, so the shared pipeline applies them to this request only.</summary>
    public static void ApplyRoute(HttpRequestMessage message, AiRoute route)
    {
        message.Options.Set(AttemptTimeoutKey, route.AttemptTimeout);
        message.Options.Set(CallTimeoutKey, route.CallTimeout);
        message.Options.Set(RetriesKey, route.TransientRetries);
    }

    public static void EnsureConfigured(AiOptions ai)
    {
        if (ai.Provider != AiProvider.OpenRouter || string.IsNullOrWhiteSpace(ai.OpenRouter.ApiKey))
        {
            throw new AiClientException("OpenRouter is not configured. Set Ai:Provider=OpenRouter and Ai:OpenRouter:ApiKey explicitly.");
        }
    }

    public static Uri Resolve(Uri baseUrl, string relative)
    {
        var root = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
        return new Uri(root, relative);
    }

    public static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string apiKey, byte[]? jsonBody = null)
    {
        var message = new HttpRequestMessage(method, uri);
        if (jsonBody is not null)
        {
            // ByteArrayContent can be re-sent by the retry handler.
            message.Content = new ByteArrayContent(jsonBody);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        message.Headers.TryAddWithoutValidation(AuthorizationHeader, "Bearer " + apiKey);
        return message;
    }

    /// <summary>A batch id comes from the provider (or a caller's store), but it goes into a URL path, so it is checked first.</summary>
    public static string RequireBatchId(string batchId)
    {
        if (string.IsNullOrWhiteSpace(batchId) || !BatchIdPattern().IsMatch(batchId))
        {
            throw new ArgumentException("The batch id is not valid.", nameof(batchId));
        }

        return batchId;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,100}\z")]
    private static partial Regex BatchIdPattern();
}
