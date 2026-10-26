using FridgeFork.Api.Endpoints;

namespace FridgeFork.Api.Auth;

/// <summary>
/// The refresh-token cookie: HttpOnly, Secure, SameSite=Strict, scoped to <c>Path=/api/v1/auth/refresh</c>, so the
/// browser sends it to that one endpoint only and scripts never see it. The <c>__Secure-</c> prefix makes browsers
/// reject it unless it is Secure. (Browsers treat <c>http://localhost</c> as secure, so it also works in development.)
/// </summary>
internal static class RefreshCookies
{
    public const string Name = "__Secure-ff-refresh";
    public const string Path = ApiV1Endpoints.Prefix + "/auth/refresh";

    public static string? Read(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Cookies.TryGetValue(Name, out var value) ? value : null;
    }

    public static void Write(HttpResponse response, Application.Users.Auth.RefreshCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(cookie);
        response.Cookies.Append(Name, cookie.Token, Options(cookie.ExpiresAt));
    }

    public static void Clear(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Cookies.Delete(Name, Options(expires: null));
    }

    private static CookieOptions Options(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = Path,
        Expires = expires,
        IsEssential = true,
    };
}

/// <summary>
/// The Origin check on cookie-authenticated requests (refresh): the browser's <c>Origin</c> must be a configured web
/// origin (<c>Cors:AllowedOrigins</c>) or the API's own origin. Browsers always send <c>Origin</c> on POST, so a
/// missing one is rejected too. SameSite=Strict already stops cross-site sends; this is defence in depth.
/// </summary>
internal sealed class OriginCheck(IConfiguration configuration)
{
    private readonly HashSet<string> _allowed = new(
        (configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []).Select(o => o.TrimEnd('/')),
        StringComparer.OrdinalIgnoreCase);

    public bool IsAllowed(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin) || origin.Contains(',', StringComparison.Ordinal))
        {
            return false;
        }

        origin = origin.TrimEnd('/');
        var self = request.Scheme + "://" + request.Host.Value;
        return _allowed.Contains(origin) || string.Equals(origin, self, StringComparison.OrdinalIgnoreCase);
    }
}
