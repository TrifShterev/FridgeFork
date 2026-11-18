using System.Net.Http.Headers;
using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace FridgeFork.Infrastructure.Ai.Gemini;

/// <summary>
/// The real Gemini client (REST <c>generateContent</c>, structured JSON output). It is the only code in FridgeFork
/// that calls Gemini.
/// <list type="bullet">
/// <item>The model id comes from <c>Ai:Model</c>; nothing is hard-coded.</item>
/// <item>The key comes from <c>Ai:Gemini:ApiKey</c>. It is sent only in the <c>x-goog-api-key</c> header, which is
/// redacted from HttpClient logs, and it is never logged or put in a URL.</item>
/// <item>Resilience: a total timeout, then retry, then a per-attempt timeout, then the request gate (pacing plus
/// the daily cap). See <c>AddAi</c>.</item>
/// <item>Every completed call logs its token counts (prompt, output, thinking, cached, total). No content is logged.</item>
/// </list>
/// It refuses to run unless <c>Ai:Provider</c> is explicitly Gemini and both the model and the key are set.
/// </summary>
public sealed partial class GeminiClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    TimeProvider timeProvider,
    ILogger<GeminiClient> logger) : IStructuredAiClient
{
    public const string HttpClientName = "FridgeFork.Gemini";
    public const string ApiKeyHeader = "x-goog-api-key";

    /// <summary>The same pipeline with the tighter user-recipe timeouts (see <see cref="UserRecipeTimeoutOptions"/>).</summary>
    public const string UserRecipeHttpClientName = "FridgeFork.Gemini.UserRecipe";

    public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Images is { Count: > 0 })
        {
            throw new AiClientException("Images are not supported by the Gemini client. Use Ai:Provider=OpenRouter for vision tasks.");
        }

        // Gemini has one configured model and no fallback model: a request for the fallback tier is refused without a call.
        if (request.Tier == AiModelTier.Fallback)
        {
            throw new AiFallbackUnavailableException("The Gemini provider has no fallback model.");
        }

        // The instant user-recipe path runs inside the user's HTTP request, so it gets the tighter deadline.
        return AiCallBudget.IsUserFacing(request.Task)
            ? AiCallBudget.RunAsync(options.Value.Gemini.UserRecipe.TotalTimeout, "Gemini", cancellationToken, ct => SendAsync(request, ct))
            : SendAsync(request, cancellationToken);
    }

    private async Task<AiJsonResponse> SendAsync(AiJsonRequest request, CancellationToken cancellationToken)
    {
        var ai = options.Value;
        if (ai.Provider != AiProvider.Gemini || string.IsNullOrWhiteSpace(ai.Model) || string.IsNullOrWhiteSpace(ai.Gemini.ApiKey))
        {
            throw new AiClientException("Gemini is not configured. Set Ai:Provider=Gemini, Ai:Model and Ai:Gemini:ApiKey explicitly.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, GeminiRequestBuilder.GenerateContentUri(ai.Gemini.BaseUrl, ai.Model))
        {
            // ByteArrayContent can be re-sent by the retry handler.
            Content = new ByteArrayContent(GeminiRequestBuilder.Serialize(GeminiRequestBuilder.Build(request, ai.Gemini))),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        message.Headers.TryAddWithoutValidation(ApiKeyHeader, ai.Gemini.ApiKey);

        var started = timeProvider.GetTimestamp();
        var http = httpClientFactory.CreateClient(AiCallBudget.IsUserFacing(request.Task) ? UserRecipeHttpClientName : HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException)
        {
            LogTransportFailure(logger, request.Task, ex.GetType().Name);
            throw new AiClientException("The Gemini request failed after retries.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var elapsedMs = (long)timeProvider.GetElapsedTime(started).TotalMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                var (status, errorMessage) = GeminiResponseParser.ParseError(body);
                var code = (int)response.StatusCode;
                LogHttpFailure(logger, request.Task, code, status ?? "unknown", errorMessage ?? string.Empty, elapsedMs);
                throw new AiClientException($"Gemini returned HTTP {code} ({status ?? "unknown"}): {errorMessage}") { StatusCode = code };
            }

            var parsed = GeminiResponseParser.Parse(body);
            LogCall(
                logger,
                request.Task,
                ai.Model,
                parsed.ModelVersion ?? "unknown",
                parsed.PromptTokens,
                parsed.CandidateTokens,
                parsed.ThoughtsTokens,
                parsed.CachedTokens,
                parsed.TotalTokens,
                parsed.BlockReason ?? parsed.RawFinishReason ?? "none",
                elapsedMs);
            return parsed.Response;
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Gemini {Task} call to {Model} ({ModelVersion}): {PromptTokens} prompt, {OutputTokens} output, {ThoughtsTokens} thinking, {CachedTokens} cached, {TotalTokens} total tokens; finish {FinishReason}; {ElapsedMs} ms")]
    private static partial void LogCall(
        ILogger logger,
        AiTask task,
        string model,
        string modelVersion,
        int promptTokens,
        int outputTokens,
        int thoughtsTokens,
        int cachedTokens,
        int totalTokens,
        string finishReason,
        long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gemini {Task} call failed: HTTP {StatusCode} {Status}: {ErrorMessage} ({ElapsedMs} ms)")]
    private static partial void LogHttpFailure(ILogger logger, AiTask task, int statusCode, string status, string errorMessage, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gemini {Task} call failed after retries: {ExceptionType}")]
    private static partial void LogTransportFailure(ILogger logger, AiTask task, string exceptionType);
}
