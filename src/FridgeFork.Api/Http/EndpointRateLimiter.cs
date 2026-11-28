using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace FridgeFork.Api.Http;

/// <summary>
/// The app's request limiter: one <see cref="PartitionedRateLimiter{TResource}"/> over every policy in
/// <see cref="RateLimits"/>, picked by the endpoint's <see cref="EnableRateLimitingAttribute"/> (what
/// <c>.RequireRateLimiting(name)</c> adds). A DI singleton, so the container disposes it when the host stops: that ends
/// the partitioned limiter's heartbeat timer and disposes every per-partition window limiter (see <see cref="RateLimits"/>
/// for why the framework's own middleware is not used).
/// </summary>
internal sealed class EndpointRateLimiter : IAsyncDisposable, IDisposable
{
    private readonly Dictionary<string, Func<HttpContext, RateLimitPartition<string>>> _policies;
    private readonly PartitionedRateLimiter<HttpContext> _limiter;

    public EndpointRateLimiter(Dictionary<string, Func<HttpContext, RateLimitPartition<string>>> policies)
    {
        _policies = policies;
        _limiter = PartitionedRateLimiter.Create<HttpContext, string>(Partition, StringComparer.Ordinal);
    }

    /// <summary>The policy an endpoint names, or <c>null</c> when it has no rate limit.</summary>
    public static string? PolicyName(Endpoint? endpoint) => endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

    public bool HasPolicy(string policyName) => _policies.ContainsKey(policyName);

    public RateLimitLease AttemptAcquire(HttpContext context) => _limiter.AttemptAcquire(context);

    public ValueTask<RateLimitLease> AcquireAsync(HttpContext context, CancellationToken cancellationToken) =>
        _limiter.AcquireAsync(context, permitCount: 1, cancellationToken);

    public void Dispose() => _limiter.Dispose();

    public ValueTask DisposeAsync() => _limiter.DisposeAsync();

    // The middleware only calls in for endpoints with a known policy; anything else gets no limit.
    private RateLimitPartition<string> Partition(HttpContext context) =>
        PolicyName(context.GetEndpoint()) is { } name && _policies.TryGetValue(name, out var policy)
            ? policy(context)
            : RateLimitPartition.GetNoLimiter(string.Empty);
}

/// <summary>
/// Applies <see cref="EndpointRateLimiter"/> to endpoints that name a policy, the same way ASP.NET Core's
/// <c>RateLimitingMiddleware</c> applies endpoint policies: <c>DisableRateLimiting</c> skips the limit; an immediate
/// acquire is tried first, then the queued acquire (every policy has a queue of 0, so it answers at once); an unknown
/// policy name is a programming error and throws; a request aborted while waiting gets no rejection; a rejected request
/// never reaches the endpoint and gets <see cref="RateLimits.RejectAsync"/> (429 with <c>Retry-After</c>). The lease is
/// held until the rest of the pipeline completes.
/// </summary>
internal sealed partial class EndpointRateLimitingMiddleware(
    RequestDelegate next,
    EndpointRateLimiter limiter,
    ILogger<EndpointRateLimitingMiddleware> logger)
{
    public Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
        {
            return next(context);
        }

        if (endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not { } enable)
        {
            return next(context);
        }

        if (enable.PolicyName is not { } policyName || !limiter.HasPolicy(policyName))
        {
            throw new InvalidOperationException(
                $"This endpoint requires a rate limiting policy with name {enable.PolicyName ?? "(none)"}, but no such policy exists.");
        }

        return InvokeLimitedAsync(context);
    }

    private async Task InvokeLimitedAsync(HttpContext context)
    {
        var lease = limiter.AttemptAcquire(context);
        if (!lease.IsAcquired)
        {
            lease.Dispose();
            try
            {
                lease = await limiter.AcquireAsync(context, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return;
            }
        }

        using (lease)
        {
            if (lease.IsAcquired)
            {
                await next(context);
                return;
            }

            LogRejected(logger);
            await RateLimits.RejectAsync(context, lease);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Rate limits exceeded, rejecting this request.")]
    private static partial void LogRejected(ILogger logger);
}
