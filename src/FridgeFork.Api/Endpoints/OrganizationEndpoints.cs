using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Admin.Organizations;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Organizations (<c>/admin/organizations</c>): companies and their company admins. SuperAdmin only: the
/// <c>superadmin</c> policy (SuperAdmin signed in with TOTP) guards the group and every handler checks again. Every write
/// is audited. Responses are <c>no-store</c>. Not behind the launch switch.
/// </summary>
internal static class OrganizationEndpoints
{
    public static RouteGroupBuilder MapAdminOrganizations(this RouteGroupBuilder v1)
    {
        var organizations = v1.MapGroup("/admin/organizations")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.SuperAdmin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        organizations.MapGet(string.Empty, async Task<Results<Ok<OrganizationListResponse>, ValidationProblem>> (
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "status"), EnumParameter(typeof(OrganizationStatusFilter))] string? status,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListOrganizationsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = new OrganizationListRequest(q, EnumParameter.Parse<OrganizationStatusFilter>(status, "status", errors), page, pageSize);
                if (EnumParameter.Problem(context, errors, ("status", typeof(OrganizationStatusFilter))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<OrganizationListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListOrganizations")
            .WithSummary("List organizations (SuperAdmin)")
            .WithDescription(
                "Ordered by name. `q` (max 100 chars) matches the name or the registry id (also without spaces, `-` and " +
                "`.`). `status` = `active` (default), `deactivated` or `all`. Paged: `page`, `pageSize` 1–100 (default 25). " +
                "Each item has its member and company-admin counts (soft-deleted accounts not counted).");

        organizations.MapGet("/{id:guid}", async Task<Results<Ok<OrganizationDetailDto>, ValidationProblem>> (
                Guid id,
                GetOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new OrganizationIdCommand(id);
                if (await ValidationFilter<OrganizationIdCommand>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetOrganization")
            .WithSummary("One organization (SuperAdmin)")
            .WithDescription("With its company admins (soft-deleted ones flagged with `deletedAt`) and member counts. 404 unknown id.");

        organizations.MapPost(string.Empty, async Task<Results<Created<OrganizationDetailDto>, ValidationProblem>> (
                OrganizationWriteRequest body,
                CreateOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<OrganizationWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var organization = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/organizations/{organization.Id}", organization);
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateOrganization")
            .WithSummary("Create an organization (SuperAdmin)")
            .WithDescription(
                "`name` 1–120 chars (names may repeat), `registryId` 1–32 chars (EIK, VAT number or Y-tunnus as written; " +
                "unique after upper-casing and removing spaces, `-` and `.`: 409 `code` = `registry-id-taken`), " +
                "`countryCode` two letters or null. Plain text only. Audited (`organizations.create`). 201 with `Location`.");

        organizations.MapPut("/{id:guid}", async Task<Results<Ok<OrganizationDetailDto>, ValidationProblem>> (
                Guid id,
                OrganizationWriteRequest body,
                UpdateOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<OrganizationWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateOrganizationCommand(id, body);
                if (await ValidationFilter<UpdateOrganizationCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UpdateOrganization")
            .WithSummary("Change an organization (SuperAdmin)")
            .WithDescription(
                "Replaces `name`, `registryId` and `countryCode` (the same rules as create; 409 `registry-id-taken` when " +
                "another organization has the registry id). 404 unknown id. Audited (`organizations.update`) when something changed.");

        organizations.MapPost("/{id:guid}/deactivate", async Task<Results<Ok<OrganizationDetailDto>, ValidationProblem>> (
                Guid id,
                DeactivateOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new OrganizationIdCommand(id);
                if (await ValidationFilter<OrganizationIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeactivateOrganization")
            .WithSummary("Deactivate an organization (SuperAdmin)")
            .WithDescription(
                "Closes its company admin tools at once (`/company/*` answers 403 `code` = `company-inactive`). Members, " +
                "their plans and shared recipes stay. Idempotent. 404 unknown id. Audited (`organizations.deactivate`).");

        organizations.MapPost("/{id:guid}/reactivate", async Task<Results<Ok<OrganizationDetailDto>, ValidationProblem>> (
                Guid id,
                ReactivateOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new OrganizationIdCommand(id);
                if (await ValidationFilter<OrganizationIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ReactivateOrganization")
            .WithSummary("Reactivate an organization (SuperAdmin)")
            .WithDescription("Opens the company admin tools again. Idempotent. 404 unknown id. Audited (`organizations.reactivate`).");

        organizations.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                DeleteOrganizationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new OrganizationIdCommand(id);
                if (await ValidationFilter<OrganizationIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DeleteOrganization")
            .WithSummary("Delete an empty organization (SuperAdmin)")
            .WithDescription(
                "Only an organization without any member, soft-deleted ones included (409 `code` = `organization-not-empty`; " +
                "erase or move them first — accounts are never detached). 404 unknown id. Audited (`organizations.delete`). 204.");

        organizations.MapPost("/{id:guid}/company-admins", async Task<Results<Created<AdminUserDto>, ValidationProblem>> (
                Guid id,
                CreateCompanyAdminRequest body,
                CreateCompanyAdminHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CreateCompanyAdminRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new CreateCompanyAdminCommand(id, body);
                if (await ValidationFilter<CreateCompanyAdminCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var user = await handler.HandleAsync(command, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/users/{user.Id}", user);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateCompanyAdmin")
            .WithSummary("Create a company admin (SuperAdmin)")
            .WithDescription(
                "A new account in the organization: the Premium plan without expiry, the `CompanyAdmin` role and a confirmed " +
                "e-mail. It signs in like any user (no forced 2FA, no admin idle timeout) and gets the Company area " +
                "(`capabilities.canManageCompanyUsers`). `password` 10–128 characters (400 on `password` when the policy " +
                "rejects it), never echoed, logged or audited. `userLimit` (required, 0–10000) is how many live accounts " +
                "this company admin may create; change it with `PUT .../company-admins/{userId}/user-limit`. 404 unknown " +
                "organization; 409 `email-taken`. Audited (`company-admins.create`, with `userLimit`). 201 with `Location` " +
                "and the account.");

        organizations.MapPut("/{id:guid}/company-admins/{userId:guid}/user-limit", async Task<Results<Ok<CompanyAdminDto>, ValidationProblem>> (
                Guid id,
                Guid userId,
                SetCompanyUserLimitRequest body,
                SetCompanyUserLimitHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<SetCompanyUserLimitRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new SetCompanyUserLimitCommand(id, userId, body);
                if (await ValidationFilter<SetCompanyUserLimitCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetCompanyUserLimit")
            .WithSummary("Change a company admin's user limit (SuperAdmin)")
            .WithDescription(
                "`userLimit` 0–10000: how many live (not soft-deleted) accounts this company admin may create. A value " +
                "below the current count is allowed: it only blocks new creations (`POST /company/users` answers 409 " +
                "`company-user-limit-reached`). Sessions stay. 404 unless the account is a company admin of this " +
                "organization; 409 `code` = `user-deleted` when it is soft-deleted. Audited " +
                "(`company-admins.user-limit-changed`, `from` and `to`) only when the value changed. Returns the company " +
                "admin with `userLimit` and `usersCreated`.");

        organizations.MapDelete("/{id:guid}/company-admins/{userId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                Guid userId,
                RevokeCompanyAdminHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RevokeCompanyAdminCommand(id, userId);
                if (await ValidationFilter<RevokeCompanyAdminCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RevokeCompanyAdmin")
            .WithSummary("Revoke a company admin (SuperAdmin)")
            .WithDescription(
                "Takes the `CompanyAdmin` role away: the account stays a member of the organization with its plan, every " +
                "session ends at once and `/company/*` answers 403 from the next request. 404 unless the account is a " +
                "company admin of this organization. Audited (`company-admins.revoke`). 204.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
