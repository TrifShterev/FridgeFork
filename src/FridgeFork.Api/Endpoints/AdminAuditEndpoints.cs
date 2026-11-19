using FridgeFork.Api.Http;
using FridgeFork.Application.Admin.Audit;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Audit log (<c>/admin/audit</c>): a read-only, filterable view of the audit trail. The <c>admin</c> policy
/// (Admin and above, signed in with TOTP) guards the group and the handler checks the level again. Responses are
/// <c>no-store</c>. Viewing is not audited, like the other admin list views.
/// </summary>
internal static class AdminAuditEndpoints
{
    public static RouteGroupBuilder MapAdminAudit(this RouteGroupBuilder v1)
    {
        var audit = v1.MapGroup("/admin/audit")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        audit.MapGet(string.Empty, async Task<Results<Ok<AdminAuditListResponse>, ValidationProblem>> (
                [AsParameters] AdminAuditListParameters parameters,
                ListAuditLogHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = parameters.ToRequest();
                if (await ValidationFilter<AdminAuditListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListAuditLog")
            .WithSummary("The audit log (Admin)")
            .WithDescription(
                "Admin and above. Newest first (`at`, then `id`). Every filter is optional and they combine: `actorId` " +
                "(exact), `actorEmail` (the actor's current e-mail contains it, case-insensitive; max 256), `action` (a code " +
                "such as `auth.login`, or a family such as `auth` for every `auth.*` code; lower-case letters, digits, `.` and " +
                "`-`, max 64), `targetType` and `targetId` (exact, max 64), `from` (inclusive) and `to` (exclusive), ISO 8601 " +
                "date-times; `from` must be before `to`. Paged: `page` (default 1), `pageSize` 1–100 (default 25); " +
                "`totalCount` counts every matching row. `details` is the stored JSON text: show it as plain text. Read-only, " +
                "not audited itself.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }

    /// <summary>Query string of <c>GET /admin/audit</c>.</summary>
    internal readonly record struct AdminAuditListParameters(
        [FromQuery(Name = "actorId")] Guid? ActorId,
        [FromQuery(Name = "actorEmail")] string? ActorEmail,
        [FromQuery(Name = "action")] string? Action,
        [FromQuery(Name = "targetType")] string? TargetType,
        [FromQuery(Name = "targetId")] string? TargetId,
        [FromQuery(Name = "from")] DateTimeOffset? From,
        [FromQuery(Name = "to")] DateTimeOffset? To,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        public AdminAuditListRequest ToRequest() =>
            new(ActorId, ActorEmail, Action, TargetType, TargetId, From, To, Page, PageSize);
    }
}
