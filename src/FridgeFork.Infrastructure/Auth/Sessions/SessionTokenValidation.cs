using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace FridgeFork.Infrastructure.Auth.Sessions;

/// <summary>
/// Runs after an access token's signature and lifetime are valid (<c>JwtBearerEvents.OnTokenValidated</c>):
/// <list type="bullet">
/// <item>tokens of a signed-out or revoked session (<c>sid</c>) are rejected at once;</item>
/// <item>admin tokens: when the session saw no request for 30 minutes, the session ends (refresh-token family revoked,
/// <c>auth.session-idle-expired</c> audited) and the request gets 401; otherwise the request counts as activity.</item>
/// </list>
/// </summary>
public static class SessionTokenValidation
{
    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var principal = context.Principal;
        if (principal is null || !Guid.TryParse(principal.FindFirst(AuthClaims.Session)?.Value, out var sessionId))
        {
            context.Fail("The access token has no session.");
            return;
        }

        var services = context.HttpContext.RequestServices;
        var activity = services.GetRequiredService<ISessionActivity>();
        if (activity.IsEnded(sessionId))
        {
            context.Fail("The session has ended.");
            return;
        }

        if (!principal.IsInRole(Roles.Admin))
        {
            return;
        }

        var settings = services.GetRequiredService<AuthSettings>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        // After a restart nothing is tracked yet: the token's issue time is the latest activity we can prove.
        var issuedAt = context.SecurityToken is JsonWebToken jwt ? jwt.IssuedAt : now;
        var last = activity.LastActivity(sessionId) ?? issuedAt;
        if (now - last <= settings.AdminIdleTimeout)
        {
            activity.Touch(sessionId, now);
            return;
        }

        activity.End(sessionId, now);
        await services.GetRequiredService<IRefreshTokenStore>().RevokeFamilyAsync(sessionId, context.HttpContext.RequestAborted);
        _ = Guid.TryParse(principal.FindFirst(AuthClaims.Subject)?.Value, out var userId);
        await services.GetRequiredService<IAuditLogWriter>().WriteAsync(
            new AuditEntry(
                userId == Guid.Empty ? null : userId,
                AuditActions.SessionIdleExpired,
                "User",
                userId == Guid.Empty ? null : userId.ToString(),
                context.HttpContext.Connection.RemoteIpAddress?.ToString(),
                JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["via"] = "access-token" })),
            context.HttpContext.RequestAborted);
        context.Fail("The admin session expired after inactivity.");
    }
}
