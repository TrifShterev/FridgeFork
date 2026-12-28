using System.Security.Claims;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Authorization;

namespace FridgeFork.Api.Auth;

/// <summary>
/// Authorization policies, built on the role ladder (SuperAdmin ⊃ Admin ⊃ Premium ⊃ Pro ⊃ User, <see cref="Roles.AtLeast"/>).
/// Endpoints use them as the first line; every <c>/me</c> and <c>/admin</c> handler checks again itself
/// (<c>AdminAccess.RequireAdmin</c> / <c>RequireSuperAdmin</c>, <c>UserAccess.RequireLevel</c>, <c>ICurrentUser</c>).
/// </summary>
internal static class AuthorizationSetup
{
    public static IServiceCollection AddFridgeForkAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, AdminOrOpsKeyHandler>();
        services.AddSingleton<IAuthorizationHandler, OpsKeyHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicies.User, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(AuthPolicies.Pro, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsAtLeast(context.User, RoleLevel.Pro)))
            .AddPolicy(AuthPolicies.Premium, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsAtLeast(context.User, RoleLevel.Premium)))
            .AddPolicy(AuthPolicies.Admin, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsAtLeast(context.User, RoleLevel.Admin))
                .RequireClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor))
            .AddPolicy(AuthPolicies.SuperAdmin, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsAtLeast(context.User, RoleLevel.SuperAdmin))
                .RequireClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor))
            // Company admins: the role claim only (orthogonal to the ladder; no TOTP requirement).
            .AddPolicy(AuthPolicies.CompanyAdmin, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsCompanyAdmin(context.User)))
            .AddPolicy(AuthPolicies.AdminOrOpsKey, policy => policy.AddRequirements(new AdminOrOpsKeyRequirement()))
            .AddPolicy(AuthPolicies.OpsKey, policy => policy.AddRequirements(new OpsKeyRequirement()));
        return services;
    }

    /// <summary>True when the principal is signed in and holds the <c>CompanyAdmin</c> role claim.</summary>
    public static bool IsCompanyAdmin(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && Roles.IsCompanyAdmin(AuthClaims.RolesOf(user));

    /// <summary>True when the principal's role claims reach <paramref name="level"/> on the ladder.</summary>
    public static bool IsAtLeast(ClaimsPrincipal user, RoleLevel level) =>
        user.Identity?.IsAuthenticated == true && Roles.AtLeast(AuthClaims.RolesOf(user), level);
}

/// <summary>An admin with TOTP, or a request with the deploy pipeline's ops key.</summary>
internal sealed class AdminOrOpsKeyRequirement : IAuthorizationRequirement;

internal sealed class AdminOrOpsKeyHandler : AuthorizationHandler<AdminOrOpsKeyRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminOrOpsKeyRequirement requirement)
    {
        var isAdmin = AuthorizationSetup.IsAtLeast(context.User, RoleLevel.Admin)
            && context.User.HasClaim(AuthClaims.AuthMethod, AuthMethods.MultiFactor);

        if (isAdmin || OpsKeyHandler.HasOpsKey(context))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>A request with the ops key; no role replaces it.</summary>
internal sealed class OpsKeyRequirement : IAuthorizationRequirement;

internal sealed class OpsKeyHandler : AuthorizationHandler<OpsKeyRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OpsKeyRequirement requirement)
    {
        if (HasOpsKey(context))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    /// <summary>The request carries the configured key (fixed-time comparison, <c>HttpCurrentUser.IsValidOpsKey</c>).</summary>
    public static bool HasOpsKey(AuthorizationHandlerContext context) =>
        context.Resource is HttpContext http && http.RequestServices.GetRequiredService<ICurrentUser>().HasOpsKey;
}
