using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Admin.Organizations;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Organizations (<c>/admin/organizations</c>): companies and their Owners (company admins). SuperAdmin only: the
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
                "Each item has its member and Owner (`companyAdminCount`) counts (soft-deleted accounts not counted).");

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
            .WithDescription(
                "With its Owners (`companyAdmins`, soft-deleted ones flagged with `deletedAt`) and member counts. 404 unknown id. " +
                "Names with `companyAdmin` or `company-admin` (fields, routes, codes) mean the **Owner** of a company; show people \"Owner\".");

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
                "`countryCode` two letters or null. `vatNumber` (optional) is the EU VAT number: it needs an EU `countryCode`, " +
                "must start with that country's prefix (the country code; Greece `EL`) and have its format, e.g. `DE123456789`; " +
                "spaces, `.`, `-` and `/` are removed and letters upper-cased, blank means none. Otherwise 400 with " +
                "`errors.vatNumber` (in the request's language, with the expected form). Plain text only. Audited " +
                "(`organizations.create`). 201 with `Location`.");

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
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("UpdateOrganization")
            .WithSummary("Change an organization (SuperAdmin)")
            .WithDescription(
                "Replaces `name`, `registryId`, `countryCode` and `vatNumber` (the same rules as create; 409 `registry-id-taken` " +
                "when another organization has the registry id). Send all four: without `vatNumber` the stored number is removed, " +
                "and a stored number that does not fit a new `countryCode` is a 400 on `vatNumber`. A changed VAT number is first " +
                "stored on the organization's customer at the payment provider, when it has one (from its next invoice on, an EU " +
                "company outside Finland then pays no VAT); it replaces a number the company typed at checkout. When the provider " +
                "refuses the number: 400 on `vatNumber`; when it fails: 502 `payment-provider-error`; nothing is saved either " +
                "way. 404 unknown id. Audited (`organizations.update`) when something changed.");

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
                "Closes its company tools at once (`/company/*` answers 403 `code` = `company-inactive`). Members, " +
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
            .WithDescription("Opens the company tools again. Idempotent. 404 unknown id. Audited (`organizations.reactivate`).");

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
            .WithSummary("Create an Owner (SuperAdmin)")
            .WithDescription(
                "A new account in the organization: the Premium plan without expiry, the `CompanyAdmin` role and a confirmed " +
                "e-mail. It signs in like any user (no forced 2FA, no admin idle timeout) and gets the Company area " +
                "(`capabilities.canManageCompanyUsers`). `password` 10–128 characters (400 on `password` when the policy " +
                "rejects it), never echoed, logged or audited. `userLimit` (required, 0–10000) is how many live accounts " +
                "this Owner may create; change it with `PUT .../company-admins/{userId}/user-limit`. An existing member becomes an " +
                "Owner with `PUT .../company-admins/{userId}`. 404 unknown " +
                "organization; 409 `email-taken`. Audited (`company-admins.create`, with `userLimit`). 201 with `Location` " +
                "and the account.");

        organizations.MapPut("/{id:guid}/company-admins/{userId:guid}", async Task<Results<Ok<OrganizationDetailDto>, ValidationProblem>> (
                Guid id,
                Guid userId,
                AssignCompanyAdminRequest body,
                AssignCompanyAdminHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AssignCompanyAdminRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new AssignCompanyAdminCommand(id, userId, body);
                if (await ValidationFilter<AssignCompanyAdminCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AssignCompanyAdmin")
            .WithSummary("Make a member the Owner (SuperAdmin)")
            .WithDescription(
                "Makes a live member of the organization an Owner, also a former one: the `CompanyAdmin` role, the Premium plan " +
                "without expiry and `userLimit` (required, 0–10000). `replaceUserId` (optional) is the present Owner they " +
                "replace, who loses the role in the same step, keeps their plan and becomes an ordinary user of the company; " +
                "without it the organization gets one more Owner. Whom to choose from: " +
                "`GET /admin/users?organizationId={id}` without the ones with `isCompanyAdmin`.\n\n" +
                "The replaced Owner's users become the new Owner's (also those of earlier Owners when the organization had none " +
                "left); members created by staff stay as they are. That may put `usersCreated` above `userLimit`, which only " +
                "blocks new accounts. When the holder of the Business subscription is not a live Owner any more, the " +
                "subscription, its payment e-mails and open checkout links move to the new Owner. Every session of both people " +
                "ends.\n\n" +
                "Repeating the call is harmless; for somebody who is an Owner already it sets `userLimit`. 400 when " +
                "`replaceUserId` is the same user; 404 unless both are members of this organization; 409 `code` = `user-deleted` when the " +
                "user is soft-deleted; 403 `user-not-manageable` for a platform administrator's account. Audited (`company-admins.assign`, and `company-admins.revoke` for the replaced one). Returns " +
                "the organization.");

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
            .WithSummary("Change an Owner's user limit (SuperAdmin)")
            .WithDescription(
                "`userLimit` 0–10000: how many live (not soft-deleted) accounts this Owner may create. A value " +
                "below the current count is allowed: it only blocks new creations (`POST /company/users` answers 409 " +
                "`company-user-limit-reached`). Sessions stay. 404 unless the account is an Owner of this " +
                "organization; 409 `code` = `user-deleted` when it is soft-deleted. Audited " +
                "(`company-admins.user-limit-changed`, `from` and `to`) only when the value changed. Returns the Owner " +
                "with `userLimit` and `usersCreated`.");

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
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RevokeCompanyAdmin")
            .WithSummary("Revoke an Owner (SuperAdmin)")
            .WithDescription(
                "Takes the `CompanyAdmin` role away: the account becomes an ordinary user of the company with the plan it has " +
                "(`PUT /admin/users/{id}/role` gives it any user plan), its user limit is cleared, every session ends at once " +
                "and `/company/*` answers 403 from the next request. While another live Owner remains, the longest-serving one " +
                "takes over the users and the Business subscription. 409 `code` = `last-owner-with-subscription` when nobody " +
                "would be left while a Business subscription runs: make another user the Owner first " +
                "(`PUT .../company-admins/{userId}` with `replaceUserId` does both in one step). 404 unless the account is an " +
                "Owner of this organization. Audited (`company-admins.revoke`). 204.");

        MapBusiness(organizations);

        return v1;
    }

    /// <summary>Business billing of an organization (D3: per kitchen, sales-led). SuperAdmin only, every write audited.</summary>
    private static void MapBusiness(RouteGroupBuilder organizations)
    {
        organizations.MapGet("/{id:guid}/business", async (
                Guid id,
                GetOrganizationBusinessHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(id, cancellationToken)))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetOrganizationBusiness")
            .WithSummary("An organization's Business plan and subscription (SuperAdmin)")
            .WithDescription(
                "`plan`, paid `kitchens`, `businessExpiresAt`, `active`, and the current (else newest) Business subscription: " +
                "`status`, `period`, `trialEndsAt` (set **only while the free trial runs**; null once it ended, also when it " +
                "was ended early and the subscription is `active`: show \"Trial ends …\" only when set), `currentPeriodEnd`, " +
                "the next charge when it renews (else null): `nextAmountNet` (excl. VAT: Business prices are net), " +
                "`nextVatAmount` (from the payment provider's preview of the next invoice; null when unknown) and " +
                "`nextAmount` (the total; equals `nextAmountNet` when `nextVatAmount` is null: say \"excl. VAT\" then), " +
                "`cancelAtPeriodEnd`, `reverseCharge` (the latest paid invoice had no VAT, e.g. EU reverse charge), and " +
                "`paymentFailedAt` + `payInvoiceUrl` (a charge failed and the provider is retrying; the hosted pay page). " +
                "`businessExpiresAt` is the period (or trial) end + the late-payment grace while it renews, exactly the " +
                "period (or trial) end once cancelled. `ownerUserId` and `ownerEmail`: the Owner who holds the subscription and " +
                "gets its payment e-mails; null when its holder is not a live Owner. While the subscription runs that means " +
                "nobody looks after it: name an Owner. 404 unknown organization.");

        organizations.MapPost("/{id:guid}/business-checkout", async (
                Guid id,
                BusinessCheckoutRequest request,
                SendBusinessCheckoutHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(id, request, cancellationToken)))
            .WithValidation<BusinessCheckoutRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SendBusinessCheckout")
            .WithSummary("E-mail a Business checkout link to the Owner (SuperAdmin)")
            .WithDescription(
                "`kitchens` 1–500, `period` `monthly` | `yearly`, optional `companyAdminUserId` (default: the first live " +
                "Owner by e-mail). The price list comes from the organization's country (`BG` → Bulgaria, else " +
                "Europe). E-mails the Owner a signed link (valid 14 days; when the Owner changes meanwhile it works for the new one) to a Stripe checkout: the Business price × " +
                "kitchens (net: `unitNet` excludes VAT, which Stripe adds where it applies), the 7-day free trial unless the organization had a Business trial, card / SEPA " +
                "Direct Debit. The checkout uses the organization's `vatNumber`; without one it has an optional VAT number " +
                "field. The onboarding fee is invoiced separately (mentioned in the e-mail only). Returns the offer and " +
                "`checkoutUrl` (forward it by hand when `emailSent` is false). 404 unknown organization; 409 " +
                "`organization-inactive`, `no-company-admin`, `business-subscription-exists`, or `business-subscription-ending` " +
                "when the running subscription is cancelled already: the Problem Details then have `endsAt` (UTC; the same date " +
                "as `currentPeriodEnd` of the organization's Business plan), and a new link can be sent after it; 403 " +
                "`feature-disabled` while checkout is off. Audited (`organizations.business-checkout-sent`).");

        organizations.MapPut("/{id:guid}/business-kitchens", async (
                Guid id,
                BusinessKitchensRequest request,
                SetBusinessKitchensHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(id, request, cancellationToken)))
            .WithValidation<BusinessKitchensRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("SetBusinessKitchens")
            .WithSummary("Change the paid kitchens of a Business subscription (SuperAdmin)")
            .WithDescription(
                "`kitchens` 1–500. Updates the Stripe subscription quantity, prorated for the rest of the period: **more** " +
                "kitchens are invoiced and charged **at once** (`always_invoice`; nothing during the free trial; a failed " +
                "charge sets `paymentFailedAt` and e-mails the Owner), **fewer** become a credit on the next " +
                "invoice (no refund). The organization's `kitchens` follow; user limits do not change (kitchens are not user " +
                "seats; they change with `PUT .../company-admins/{userId}/user-limit`). 409 `no-business-subscription`. " +
                "Audited (`organizations.business-kitchens-changed`, `from` and `to`). Returns the Business plan.");

        organizations.MapPost("/{id:guid}/business-cancel", async (
                Guid id,
                CancelBusinessSubscriptionHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(id, cancellationToken)))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithName("CancelBusinessSubscription")
            .WithSummary("Cancel a Business subscription at the period end (SuperAdmin)")
            .WithDescription(
                "The subscription will not renew; Business access stays until exactly the period (or trial) end " +
                "(`businessExpiresAt` loses the late-payment grace). Repeating it is " +
                "harmless. 409 `no-business-subscription`. Audited (`organizations.business-canceled`). Returns the Business plan.");
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
