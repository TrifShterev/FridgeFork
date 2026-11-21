namespace FridgeFork.Api.Middleware;

/// <summary>
/// Adds baseline security headers, and <c>X-Robots-Tag: noindex</c>, to every response. HSTS is added separately by
/// <c>UseHsts()</c> outside Development.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
{
    private const string PermissionsPolicy =
        "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), " +
        "microphone=(), payment=(), usb=(), browsing-topics=()";

    // The API serves JSON only, so nothing may be loaded, framed or executed from its responses.
    private const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";

    private readonly bool _isDevelopment = environment.IsDevelopment();

    public Task InvokeAsync(HttpContext context)
    {
        var isDevelopment = _isDevelopment;
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;

            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = PermissionsPolicy;
            headers["Cross-Origin-Opener-Policy"] = "same-origin";

            // Nothing the API host serves should rank (docs/seo-plan.md): the public pages are rendered by the web host.
            // This also covers GET /recipes/{slug} of a non-indexable (gotvach.bg) recipe.
            headers["X-Robots-Tag"] = "noindex";

            // The Scalar UI (Development only) needs scripts and styles, so it keeps the browser default.
            var isScalar = isDevelopment && context.Request.Path.StartsWithSegments("/scalar");
            if (!isScalar)
            {
                headers.ContentSecurityPolicy = ApiContentSecurityPolicy;
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}

internal static class SecurityHeadersMiddlewareExtensions
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.UseMiddleware<SecurityHeadersMiddleware>();
}
