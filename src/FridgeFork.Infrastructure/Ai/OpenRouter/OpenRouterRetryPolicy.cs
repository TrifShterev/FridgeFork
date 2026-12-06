using System.Net;
using FridgeFork.Application.Translation.Ai.Routing;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;
using Polly.Timeout;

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

    /// <summary>The most retries any request may be given (the pipeline's ceiling; the route's own count is applied per request).</summary>
    public const int RetryCeiling = 10;

    /// <summary>
    /// Makes a retry strategy follow the request: the number of retries and the back-off delay come from the request's route
    /// (<see cref="OpenRouterHttp.RetriesKey"/>, set by <see cref="OpenRouterHttp.ApplyRoute"/>) and the live AI settings, not from values frozen when the
    /// pipeline was built. A request without route options (batch reads, deletes) keeps <paramref name="defaultRetries"/> and the delays of <paramref name="router"/>.
    /// A server-sent Retry-After still wins.
    /// </summary>
    public static void UsePerRequestSettings(HttpRetryStrategyOptions options, OpenRouterOptions router, int defaultRetries, IAiRouteProvider? routes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(router);
        var inner = options.ShouldHandle;
        options.MaxRetryAttempts = RetryCeiling;
        options.ShouldHandle = async args =>
            args.AttemptNumber < RetriesOf(args.Context, defaultRetries) && await inner(args);

        var maxDelay = router.MaxRetryDelay;
        options.DelayGenerator = async args =>
        {
            var server = GetServerDelay(args.Outcome, routes is null ? maxDelay : (await routes.GetSettingsAsync(args.Context.CancellationToken)).MaxRetryDelay);
            if (server is not null)
            {
                return server;
            }

            var settings = routes is null ? null : await routes.GetSettingsAsync(args.Context.CancellationToken);
            return ComputeBackoff(
                args.AttemptNumber,
                settings?.RetryBaseDelay ?? router.RetryBaseDelay,
                settings?.MaxRetryDelay ?? router.MaxRetryDelay,
                Random.Shared.NextDouble());
        };
    }

    /// <summary>Exponential back-off (base * 2^attempt) capped at the maximum, with up to 50 % jitter taken off. <paramref name="jitter"/> is 0 to 1.</summary>
    public static TimeSpan ComputeBackoff(int attemptNumber, TimeSpan baseDelay, TimeSpan maxDelay, double jitter)
    {
        var factor = Math.Pow(2, Math.Min(Math.Max(attemptNumber, 0), 20));
        var delay = TimeSpan.FromTicks((long)Math.Min(maxDelay.Ticks, baseDelay.Ticks * factor));
        return TimeSpan.FromTicks((long)(delay.Ticks * (1d - (0.5d * Math.Clamp(jitter, 0d, 1d)))));
    }

    /// <summary>The timeout of a request: the per-request value when its route set one, otherwise the pipeline default.</summary>
    public static TimeSpan TimeoutOf(Polly.ResilienceContext context, HttpRequestOptionsKey<TimeSpan> key, TimeSpan fallback) =>
        context.GetRequestMessage() is { } message && message.Options.TryGetValue(key, out var value) && value > TimeSpan.Zero ? value : fallback;

    /// <summary>The retry count of a request: the per-request value when its route set one, otherwise the pipeline default.</summary>
    public static int RetriesOf(Polly.ResilienceContext context, int fallback) =>
        context.GetRequestMessage() is { } message && message.Options.TryGetValue(OpenRouterHttp.RetriesKey, out var value) ? Math.Clamp(value, 0, RetryCeiling) : fallback;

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
