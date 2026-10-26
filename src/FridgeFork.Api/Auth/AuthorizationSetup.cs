using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Authorization;

namespace FridgeFork.Api.Auth;

/// <summary>
/// Authorization policies. Endpoints use them as the first line; every <c>/me</c> and <c>/admin</c> handler checks
/// again itself (<c>AdminAccess.RequireAdmin</c>, <c>ICurrentUser</c>).
/// </summary>
internal static class AuthorizationSetup
{
    public static IServiceCollection AddFridgeForkAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, AdminOrOpsKeyHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicies.User, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(AuthPolicies.Admin, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(Roles.Admin)
                .RequireClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor))
            .AddPolicy(AuthPolicies.AdminOrOpsKey, policy => policy.AddRequirements(new AdminOrOpsKeyRequirement()));
        return services;
    }
}

/// <summary>An admin with TOTP, or a request with the deploy pipeline's ops key.</summary>
internal sealed class AdminOrOpsKeyRequirement : IAuthorizationRequirement;

internal sealed class AdminOrOpsKeyHandler : AuthorizationHandler<AdminOrOpsKeyRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminOrOpsKeyRequirement requirement)
    {
        var isAdmin = context.User.Identity?.IsAuthenticated == true
            && context.User.IsInRole(Roles.Admin)
            && context.User.HasClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor);

        var hasOpsKey = context.Resource is HttpContext http
            && http.RequestServices.GetRequiredService<ICurrentUser>().HasOpsKey;

        if (isAdmin || hasOpsKey)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
