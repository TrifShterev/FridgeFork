using FridgeFork.Application.Users.Logins;
using FridgeFork.Infrastructure.Auth.External;

namespace FridgeFork.Api.Auth;

/// <summary>
/// The short-lived cookie that binds "connect a provider" to the browser that asked: written by
/// <c>POST /me/logins/{provider}/link</c>, read and deleted by the start endpoint in link mode. HttpOnly, Secure, SameSite=Lax
/// (the start is a top-level navigation) and scoped to the external sign-in path. Its value is encrypted
/// (<see cref="Application.Abstractions.Auth.IExternalLinkTickets"/>).
/// </summary>
internal static class ExternalLinkCookies
{
    public const string Name = "__Secure-ff-external-link";

    public static void Write(HttpResponse response, LoginLinkStart start)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(start);
        response.Cookies.Append(Name, start.Ticket, Options(start.Lifetime));
    }

    /// <summary>The cookie's value, or null. It works once: the response deletes it.</summary>
    public static string? Take(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Cookies.TryGetValue(Name, out var value))
        {
            return null;
        }

        context.Response.Cookies.Delete(Name, Options(maxAge: null));
        return value;
    }

    private static CookieOptions Options(TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = ExternalAuth.BasePath,
        MaxAge = maxAge,
        IsEssential = true,
    };
}
