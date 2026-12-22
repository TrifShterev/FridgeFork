using FridgeFork.Api.Http;
using FridgeFork.Application.Admin.FeatureSwitches;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Feature switches (<c>/admin/features/{key}</c>): a feature's global switch and its per-company overrides
/// (docs/smart-shopping-basket-plan.md §11). Keys: <c>smart-basket</c> and <c>nutrition</c>; any other key answers 400. Admin
/// and above (the <c>admin</c> policy: Admin signed in with TOTP; a CompanyAdmin is not enough), and every handler checks
/// again. Every change is audited. Responses are <c>no-store</c>. Not behind the launch switch.
/// </summary>
internal static class AdminFeatureEndpoints
{
    public static RouteGroupBuilder MapAdminFeatures(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var features = v1.MapGroup("/admin/features")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        features.MapGet("/{key}", async Task<Results<Ok<FeatureSwitchDto>, ValidationProblem>> (
                string key,
                GetFeatureSwitchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new FeatureKeyQuery(key);
                if (await ValidationFilter<FeatureKeyQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("GetFeatureSwitch")
            .WithSummary("A feature's global switch and company overrides (Admin)")
            .WithDescription(
                "`key`: `smart-basket` or `nutrition` (400 otherwise). `enabled` is the effective global value: the switch an Admin saved " +
                "(`source` = `admin`, with `updatedAt`), else the configuration fallback (`source` = `configuration`; for " +
                "`smart-basket` that is `ShoppingBasket:Enabled`, for `nutrition` `Nutrition:Enabled`; both off in production). " +
                "`configurationEnabled` is that fallback. " +
                "`organizations` lists only the companies with an override (`enabled` true = always on, false = always off; " +
                "`isDeactivated`: no effect until reactivated), ordered by name; every other company follows the global " +
                "switch. Pick companies with `GET /admin/retailers/organization-options`. Not audited.");

        features.MapPut("/{key}", async Task<Results<Ok<FeatureSwitchDto>, ValidationProblem>> (
                string key,
                SetFeatureSwitchRequest body,
                SetFeatureSwitchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetFeatureSwitchCommand(key, body);
                if (await ValidationFilter<SetFeatureSwitchCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .WithName("SetFeatureSwitch")
            .WithSummary("Switch a feature on or off for everyone (Admin)")
            .WithDescription(
                "`{ enabled }`. Saves the global switch: from then on the configuration fallback no longer applies. Companies " +
                "set to always on / always off keep their override. Plan rules still apply on top (the Smart Shopping " +
                "Basket stays Pro and above). Takes effect on the next request (users see it on their next `GET /me` or " +
                "session refresh). Audited (`features.updated`, with the value and source before) on every save. Returns " +
                "the feature as `GET` does.");

        features.MapPut("/{key}/organizations/{organizationId:guid}", async Task<Results<Ok<FeatureSwitchDto>, ValidationProblem>> (
                string key,
                Guid organizationId,
                SetOrganizationFeatureRequest body,
                SetOrganizationFeatureHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<SetOrganizationFeatureRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new SetOrganizationFeatureCommand(key, organizationId, body);
                if (await ValidationFilter<SetOrganizationFeatureCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetOrganizationFeatureOverride")
            .WithSummary("Set a company's override of a feature (Admin)")
            .WithDescription(
                "`{ mode }`: `inherit` (follow the global switch; removes the override), `on` (always on for the company's " +
                "members) or `off` (always off). Applies only while the company is active; members' plan rules still apply " +
                "(the Smart Shopping Basket stays Pro and above). 404 unknown organization. Audited " +
                "(`features.organization-updated`, `modeBefore` and `mode`) on every save. Returns the feature as `GET` does.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
