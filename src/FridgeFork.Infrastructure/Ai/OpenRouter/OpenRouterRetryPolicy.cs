using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// Retry for OpenRouter. Back-off is exponential with jitter; a server-sent <c>Retry-After</c> is honoured. Every delay is
/// capped at <c>MaxRetryDelay</c>.
/// <list type="bullet">
/// <item><see cref="CreateTransientOptions"/> (chat completions, batch reads): retries 408, 429, 5xx, network errors and attempt timeouts.</item>
/// <item><see cref="CreateSubmitOptions"/> (batch submit): retries only 429, where the batch was certainly not stored. Any
/// other failure may have stored the batch, and a retry could bill it twice, so it surfaces to the caller instead.</item>
/// </list>
/// </summary>
public static class OpenRouterRetryPolicy
{
    public static HttpRetryStrategyOptions CreateTransientOptions(OpenRouterOptions router) =>
        Create(router, null);

    /// <summary>The vision path: the transient policy with <c>Vision.TransientRetries</c> retries (default 1).</summary>
    public static HttpRetryStrategyOptions CreateVisionOptions(OpenRouterOptions router)
    {
        var options = Create(router, null);
        options.MaxRetryAttempts = Math.Max(1, router.Vision.TransientRetries);
        return options;
    }

    public static HttpRetryStrategyOptions CreateSubmitOptions(OpenRouterOptions router) =>
        Create(router, static args => ValueTask.FromResult(args.Outcome.Result?.StatusCode == HttpStatusCode.TooManyRequests));

    private static HttpRetryStrategyOptions Create(
        OpenRouterOptions router,
        Func<RetryPredicateArguments<HttpResponseMessage>, ValueTask<bool>>? shouldHandle)
    {
        ArgumentNullException.ThrowIfNull(router);
        var maxDelay = router.MaxRetryDelay;
        var options = new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = router.MaxRetryAttempts,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = router.RetryBaseDelay,
            MaxDelay = maxDelay,
            ShouldRetryAfterHeader = false,
            DelayGenerator = args => ValueTask.FromResult(GetServerDelay(args.Outcome, maxDelay)),
        };

        if (shouldHandle is not null)
        {
            options.ShouldHandle = args => shouldHandle(args);
        }

        return options;
    }

    /// <summary>The server-requested delay (capped), or null to use exponential back-off.</summary>
    public static TimeSpan? GetServerDelay(Outcome<HttpResponseMessage> outcome, TimeSpan maxDelay)
    {
        if (outcome.Result?.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        var delay = retryAfter.Delta ?? (retryAfter.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (delay is not { } value)
        {
            return null;
        }

        return value < TimeSpan.Zero ? TimeSpan.Zero : value > maxDelay ? maxDelay : value;
    }
}
