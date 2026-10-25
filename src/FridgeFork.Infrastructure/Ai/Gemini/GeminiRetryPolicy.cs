using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace FridgeFork.Infrastructure.Ai.Gemini;

/// <summary>
/// Retry for Gemini: it covers transient failures, meaning 408, 429, 5xx, network errors and attempt timeouts (the
/// <see cref="HttpClientResiliencePredicates.IsTransient(Outcome{HttpResponseMessage})"/> defaults). Back-off is
/// exponential with jitter. A server-sent delay is honoured: a <c>Retry-After</c> header, or a
/// <c>google.rpc.RetryInfo.retryDelay</c> in the 429 body. Every delay is capped at <c>MaxRetryDelay</c>.
/// </summary>
public static class GeminiRetryPolicy
{
    public static HttpRetryStrategyOptions CreateOptions(GeminiOptions gemini)
    {
        ArgumentNullException.ThrowIfNull(gemini);
        var maxDelay = gemini.MaxRetryDelay;
        return new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = gemini.MaxRetryAttempts,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = gemini.RetryBaseDelay,
            MaxDelay = maxDelay,
            ShouldRetryAfterHeader = false,
            DelayGenerator = args => GetServerDelayAsync(args.Outcome, maxDelay, args.Context.CancellationToken),
        };
    }

    /// <summary>The server-requested delay (capped), or null to use exponential back-off.</summary>
    public static async ValueTask<TimeSpan?> GetServerDelayAsync(
        Outcome<HttpResponseMessage> outcome,
        TimeSpan maxDelay,
        CancellationToken cancellationToken)
    {
        if (outcome.Result is not { } response)
        {
            return null;
        }

        TimeSpan? delay = null;
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            delay = retryAfter.Delta
                ?? (retryAfter.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        }
        else if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // Buffer first, so the body can still be read later if this was the last attempt.
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            delay = GeminiResponseParser.ParseRetryDelay(body);
        }

        if (delay is not { } value)
        {
            return null;
        }

        return value < TimeSpan.Zero ? TimeSpan.Zero : value > maxDelay ? maxDelay : value;
    }
}
