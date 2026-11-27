using FridgeFork.Api.Endpoints;
using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Legal;
using Microsoft.Extensions.Caching.Memory;

namespace FridgeFork.Api.Middleware;

/// <summary>
/// The legal re-acceptance gate. While a signed-in account has changed legal documents to accept (<c>pendingLegal</c> on
/// <c>GET /me</c>), every write (any method but GET, HEAD, OPTIONS) under <c>/api/v1/me</c>, <c>/api/v1/admin</c> and <c>/api/v1/company</c> is
/// answered 403 <c>forbidden</c> with <c>code</c> = <c>legal-acceptance-required</c>, except endpoints marked
/// <see cref="AllowPendingLegalAcceptance"/> (<c>POST /me/legal-acceptance</c> itself).
/// <para>
/// Runs after authentication, authorization and rate limiting, so guests, unauthorized and throttled requests never get
/// here; requests with only the ops key (no user) pass. Reads never touch the database. A write costs one small query
/// (<c>LegalAcceptanceGate</c>) until the account is found up to date; that answer is cached in memory for
/// <see cref="UpToDateCacheDuration"/>. Pending answers are never cached, so an acceptance takes effect at once on every
/// instance. Documents only become pending through a deploy (a new <c>LegalDocuments.CurrentVersion</c>), which restarts
/// the process and clears the cache.
/// </para>
/// </summary>
internal sealed class LegalAcceptanceMiddleware(RequestDelegate next, IMemoryCache cache)
{
    public static readonly TimeSpan UpToDateCacheDuration = TimeSpan.FromMinutes(10);

    private static readonly PathString Me = ApiV1Endpoints.Prefix + "/me";
    private static readonly PathString Admin = ApiV1Endpoints.Prefix + "/admin";
    private static readonly PathString Company = ApiV1Endpoints.Prefix + "/company";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!Applies(context))
        {
            await next(context);
            return;
        }

        var caller = context.RequestServices.GetRequiredService<ICurrentUser>();
        if (!caller.IsAuthenticated || caller.UserId is not { } userId)
        {
            await next(context);
            return;
        }

        var key = CacheKey(userId);
        if (!cache.TryGetValue(key, out _))
        {
            var gate = context.RequestServices.GetRequiredService<LegalAcceptanceGate>();
            if (await gate.IsPendingAsync(userId, context.RequestAborted))
            {
                await Problems.Create(
                        context,
                        StatusCodes.Status403Forbidden,
                        ProblemTypes.Forbidden,
                        ProblemMessages.TitleLegalAcceptanceRequired,
                        ProblemMessages.DetailLegalAcceptanceRequired,
                        new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ForbiddenCodes.LegalAcceptanceRequired })
                    .ExecuteAsync(context);
                return;
            }

            cache.Set(key, true, UpToDateCacheDuration);
        }

        await next(context);
    }

    private static string CacheKey(Guid userId) => "legal-up-to-date:" + userId.ToString("N");

    private static bool Applies(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
        {
            return false;
        }

        if (!request.Path.StartsWithSegments(Me) && !request.Path.StartsWithSegments(Admin) && !request.Path.StartsWithSegments(Company))
        {
            return false;
        }

        // No endpoint: 404/405 follows anyway. Marked endpoints are the way out of the gate.
        var endpoint = context.GetEndpoint();
        return endpoint is not null && endpoint.Metadata.GetMetadata<AllowPendingLegalAcceptance>() is null;
    }
}

/// <summary>Endpoint metadata: this <c>/me</c> or <c>/admin</c> write stays open while legal documents are pending.</summary>
internal sealed class AllowPendingLegalAcceptance
{
    public static AllowPendingLegalAcceptance Instance { get; } = new();
}

internal static class LegalAcceptanceMiddlewareExtensions
{
    /// <summary>Adds the legal re-acceptance gate (after <c>UseAuthorization</c> and <c>UseFridgeForkRateLimits</c>).</summary>
    public static IApplicationBuilder UseLegalAcceptanceGate(this IApplicationBuilder app) =>
        app.UseMiddleware<LegalAcceptanceMiddleware>();

    /// <summary>Keeps this endpoint open while legal documents are pending (see <see cref="LegalAcceptanceMiddleware"/>).</summary>
    public static RouteHandlerBuilder AllowPendingLegalAcceptance(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(Middleware.AllowPendingLegalAcceptance.Instance);
}
