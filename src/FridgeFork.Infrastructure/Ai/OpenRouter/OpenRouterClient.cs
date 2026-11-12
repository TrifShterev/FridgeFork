using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// The real synchronous client (OpenRouter <c>chat/completions</c>, strict structured output) for <see cref="IStructuredAiClient"/>.
/// It is, with <see cref="OpenRouterBatchClient"/>, the only code in FridgeFork that calls OpenRouter.
/// <list type="bullet">
/// <item>The model id comes from configuration (<c>ClassificationModel</c> or <c>InstantModel</c> by task; nothing is hard-coded).
/// A failed or invalid answer is retried once on <c>FallbackModel</c> (see <see cref="AiModelFallback"/>).</item>
/// <item>The key comes from <c>Ai:OpenRouter:ApiKey</c>. It is sent only in the <c>Authorization</c> header, which is
/// redacted from HttpClient logs, and it is never logged or put in a URL.</item>
/// <item>Resilience: a total timeout, then retry, then a per-attempt timeout, then the request gate (pacing plus the daily cap). See <c>AddAi</c>.</item>
/// <item>Every completed call logs its token counts and cost. No content is logged.</item>
/// </list>
/// It refuses to run unless <c>Ai:Provider</c> is explicitly OpenRouter and the key is set.
/// </summary>
public sealed partial class OpenRouterClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    TimeProvider timeProvider,
    ILogger<OpenRouterClient> logger) : IStructuredAiClient
{
    public const string HttpClientName = "FridgeFork.OpenRouter";

    /// <summary>The same pipeline with the tighter user-recipe timeouts (see <see cref="UserRecipeTimeoutOptions"/>).</summary>
    public const string UserRecipeHttpClientName = "FridgeFork.OpenRouter.UserRecipe";

    /// <summary>The same pipeline with the vision timeouts and one transient retry (see <see cref="VisionTimeoutOptions"/>).</summary>
    public const string VisionHttpClientName = "FridgeFork.OpenRouter.Vision";

    public async Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);

        var router = ai.OpenRouter;
        var primaryModel = router.ModelFor(request.Task);
        var fallbackModel = router.FallbackFor(request.Task);

        // The caller asked for the fallback model itself (its own check of a valid primary answer failed): one call, no more fallback.
        if (request.Tier == AiModelTier.Fallback)
        {
            if (!AiModelFallback.HasFallback(primaryModel, fallbackModel))
            {
                throw new AiFallbackUnavailableException("No fallback model is configured for this task (Ai:OpenRouter:FallbackModel / VisionFallbackModel).");
            }

            return (await SendAsync(request, fallbackModel!, cancellationToken)) with { FromFallback = true };
        }

        Task<AiJsonResponse> Run(CancellationToken ct) => AiModelFallback.RunAsync(
            logger,
            request.Task,
            primaryModel,
            fallbackModel,
            request.ResponseSchema,
            (model, token) => SendAsync(request, model, token),
            ct);

        // The user-facing paths (instant user-recipe translation, fridge vision) run inside the user's HTTP request:
        // one tight deadline covers primary plus fallback.
        return AiCallBudget.IsUserFacing(request.Task)
            ? await AiCallBudget.RunAsync(AiCallBudget.TotalFor(request.Task, router), "OpenRouter", cancellationToken, Run)
            : await Run(cancellationToken);
    }

    /// <summary>
    /// One synchronous call on exactly <paramref name="model"/>, with the normal retries and no model fallback. The batch
    /// client uses it to run requests one by one on the fallback model.
    /// </summary>
    internal async Task<AiJsonResponse> SendAsync(AiJsonRequest request, string model, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ai = options.Value;
        OpenRouterHttp.EnsureConfigured(ai);

        var router = ai.OpenRouter;
        using var message = OpenRouterHttp.CreateRequest(
            HttpMethod.Post,
            OpenRouterHttp.Resolve(router.BaseUrl, "chat/completions"),
            router.ApiKey!,
            OpenRouterRequestBuilder.Serialize(OpenRouterRequestBuilder.BuildChat(request, router, model)));

        var started = timeProvider.GetTimestamp();
        var http = httpClientFactory.CreateClient(
            request.Task == AiTask.DetectFridgeProducts ? VisionHttpClientName
            : AiCallBudget.IsUserFacing(request.Task) ? UserRecipeHttpClientName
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
                model,
                parsed.Model ?? "unknown",
                parsed.PromptTokens,
                parsed.CompletionTokens,
                parsed.ReasoningTokens,
                parsed.CachedTokens,
                parsed.Cost ?? 0m,
                parsed.RawFinishReason ?? "none",
                elapsedMs);
            return parsed.Response with { Model = model };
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
