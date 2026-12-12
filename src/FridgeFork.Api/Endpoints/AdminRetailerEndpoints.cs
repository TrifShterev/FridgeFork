using FridgeFork.Api.Http;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Retailers (<c>/admin/retailers</c>) and the shop-hint review (<c>/admin/shop-hints</c>,
/// <c>/admin/products/{id}/shop-hints</c>, <c>/admin/products/{id}/catalogue-hints</c>) of the Smart Shopping Basket.
/// Admin and above: the <c>admin</c> policy (Admin signed in with TOTP) guards the group and every handler checks again. Every change is audited. Responses are
/// <c>no-store</c>. Not behind the launch switch. There is no delete: a retailer is disabled instead.
/// </summary>
internal static class AdminRetailerEndpoints
{
    public static RouteGroupBuilder MapAdminRetailers(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var admin = v1.MapGroup("/admin")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        MapRetailers(admin.MapGroup("/retailers"));
        MapShopHints(admin);
        return v1;
    }

    private static void MapRetailers(RouteGroupBuilder retailers)
    {
        retailers.MapGet(string.Empty, async Task<Results<Ok<AdminRetailerListResponse>, ValidationProblem>> (
                [FromQuery(Name = "country")] string? country,
                ListAdminRetailersHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AdminRetailerListQuery(country);
                if (await ValidationFilter<AdminRetailerListQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListAdminRetailers")
            .WithSummary("List retailers (Admin)")
            .WithDescription(
                "Every retailer, enabled or not, public or restricted, ordered by country, sort order, name and code, each " +
                "with its `grantCount`. Optional `country` (two letters) filters.");

        retailers.MapGet("/organization-options", async Task<Results<Ok<RetailerOrganizationOptionsResponse>, ValidationProblem>> (
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "limit")] int? limit,
                ListRetailerOrganizationOptionsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new RetailerOrganizationOptionsQuery(q, limit);
                if (await ValidationFilter<RetailerOrganizationOptionsQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListRetailerOrganizationOptions")
            .WithSummary("Organizations to grant a retailer to (Admin)")
            .WithDescription(
                "The organization picker of the grant form: `{ id, name, isActive }` only, no member data. Optional `q` " +
                "(max 100 chars plain text) matches the name (and the registry id); `limit` 1–50 (default 20). Active and " +
                "deactivated organizations, ordered by name. Not audited.");

        retailers.MapGet("/{id:guid}", async Task<Results<Ok<AdminRetailerDto>, ValidationProblem>> (
                Guid id,
                GetAdminRetailerHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new RetailerIdQuery(id);
                if (await ValidationFilter<RetailerIdQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminRetailer")
            .WithSummary("One retailer (Admin)")
            .WithDescription("404 unknown id.");

        retailers.MapPost(string.Empty, async Task<Results<Created<AdminRetailerDto>, ValidationProblem>> (
                RetailerWriteRequest body,
                CreateRetailerHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<RetailerWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var retailer = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/retailers/{retailer.Id}", retailer);
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateRetailer")
            .WithSummary("Add a retailer (Admin)")
            .WithDescription(
                "`code` 1–40 letters, digits and single hyphens (stored lower-case; 409 `code` = `retailer-code-taken`), " +
                "`name` 1–80 chars plain text, `countryCode` two letters, `kind`, `visibility`, `isEnabled`, `sortOrder` " +
                "0–10000, `searchLanguage`. URLs (max 300): `homeUrl` absolute https without credentials or fragment, its " +
                "host allowed by `ShoppingBasket:AllowedHostSuffixes` (empty = any); `searchUrlTemplate` and optional " +
                "`productUrlTemplate` https on the same host and port as `homeUrl`, exactly one `{q}` in the query or the " +
                "last path segment, no other braces, credentials or fragment. `capabilities` are set by the server " +
                "(`searchLink`, plus `productLink` with a product template). Audited (`retailers.create`). 201 with `Location`.");

        retailers.MapPut("/{id:guid}", async Task<Results<Ok<AdminRetailerDto>, ValidationProblem>> (
                Guid id,
                RetailerWriteRequest body,
                UpdateRetailerHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<RetailerWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateRetailerCommand(id, body);
                if (await ValidationFilter<UpdateRetailerCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UpdateRetailer")
            .WithSummary("Change a retailer (Admin)")
            .WithDescription(
                "Replaces every field (the same rules as create; 409 `retailer-code-taken`). Set `isEnabled` false to " +
                "hide it from everyone; there is no delete. Grants and remembered shops are kept. 404 unknown id. " +
                "Audited (`retailers.update`, each changed field before and after) when something changed.");

        retailers.MapGet("/{id:guid}/grants", async Task<Results<Ok<RetailerGrantListResponse>, ValidationProblem>> (
                Guid id,
                ListRetailerGrantsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new RetailerIdQuery(id);
                if (await ValidationFilter<RetailerIdQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListRetailerGrants")
            .WithSummary("A retailer's access grants (Admin)")
            .WithDescription(
                "Newest first, each with the user's e-mail or the organization's name. 404 unknown retailer.");

        retailers.MapPost("/{id:guid}/grants", async Task<Results<Created<RetailerGrantDto>, ValidationProblem>> (
                Guid id,
                AddRetailerGrantRequest body,
                AddRetailerGrantHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddRetailerGrantRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new AddRetailerGrantCommand(id, body);
                if (await ValidationFilter<AddRetailerGrantCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var grant = await handler.HandleAsync(command, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/retailers/{id}/grants/{grant.Id}", grant);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddRetailerGrant")
            .WithSummary("Grant a retailer to a user or an organization (Admin)")
            .WithDescription(
                "Exactly one of `userEmail`, `userId` and `organizationId` (400 on `target` otherwise); optional `note` " +
                "(max 200 chars plain text). An organization grant applies to its members while the organization is " +
                "active. Granting a public retailer is allowed and harmless. 404 unknown retailer, user or organization; " +
                "409 `code` = `retailer-grant-exists`. Audited (`retailers.grant`; ids only, never the e-mail). 201.");

        retailers.MapDelete("/{id:guid}/grants/{grantId:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                Guid grantId,
                RevokeRetailerGrantHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RevokeRetailerGrantCommand(id, grantId);
                if (await ValidationFilter<RevokeRetailerGrantCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RevokeRetailerGrant")
            .WithSummary("Revoke a retailer access grant (Admin)")
            .WithDescription(
                "The retailer disappears for that user or organization on their next request. 404 when no such grant exists " +
                "on the retailer. Audited (`retailers.revoke`). 204.");
    }

    private static void MapShopHints(RouteGroupBuilder admin)
    {
        admin.MapGet("/shop-hints", async Task<Results<Ok<ShopHintPageResponse>, ValidationProblem>> (
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                [FromQuery(Name = "status"), EnumParameter(typeof(ShopHintStatus))] string? status,
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListShopHintsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                var parsedStatus = EnumParameter.Parse<ShopHintStatus>(status, "status", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language)), ("status", typeof(ShopHintStatus))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new ShopHintQueueQuery(language ?? context.GetRequestLanguage(), parsedStatus, page, pageSize, q);
                if (await ValidationFilter<ShopHintQueueQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListShopHints")
            .WithSummary("Shop-hint review queue (Admin)")
            .WithDescription(
                "Products whose search term in `lang` (`bg`, `en`, `fi`; default the request language) or whose typical " +
                "pack has `status` (`draft` by default, or `reviewed`), most shopping lists first. With `q` (trimmed, " +
                "1–100 characters of plain text) it lists instead every catalogue product whose external id or name in " +
                "any language contains `q` (case-insensitive), with or without hints, and `status` is not applied (the " +
                "response still echoes it); this is how a product without hints is reached. Each row has the product's " +
                "stored names in every language (any translation status), both hints as stored (any status) and " +
                "`listCount`. Paged: `page`, `pageSize` 1–100 (default 25). Users only ever see `reviewed` hints.");

        admin.MapPut("/products/{id:guid}/shop-hints", async Task<Results<Ok<ShopHintDto>, ValidationProblem>> (
                Guid id,
                ReviewShopHintsRequest body,
                ReviewShopHintsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<ReviewShopHintsRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new ReviewShopHintsCommand(id, body);
                if (await ValidationFilter<ReviewShopHintsCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ReviewShopHints")
            .WithSummary("Approve or edit a product's shop hints (Admin)")
            .WithDescription(
                "`lang` (required) names the search term's language. `shopSearchTerm` (1–80 chars plain text) or " +
                "`removeShopSearchTerm`; `typicalPack` (a single amount above 0 in a real unit) or `removeTypicalPack`; " +
                "`approve` marks the new or existing values `reviewed` (without it new values are stored as `draft`). At " +
                "least one must ask for something. 404 unknown product; 409 `code` = `product-translation-missing` when " +
                "the product has no `lang` translation to hold the term. Audited (`products.shop-hints-reviewed`). " +
                "Returns the product's hints afterwards.");

        admin.MapPut("/products/{id:guid}/catalogue-hints", async Task<Results<Ok<ShopHintDto>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "lang"), EnumParameter(typeof(Language))] string? lang,
                UpdateCatalogueHintsRequest body,
                UpdateCatalogueHintsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<UpdateCatalogueHintsRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateCatalogueHintsCommand(id, language ?? context.GetRequestLanguage(), body);
                if (await ValidationFilter<UpdateCatalogueHintsCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateProductCatalogueHints")
            .WithSummary("Correct a product's names and set its shop hints in every language (Admin)")
            .WithDescription(
                "One call from the shop-hint card, applied in one unit of work. `bg`, `en`, `fi` (each optional): `name` " +
                "(1–100 chars plain text) replaces that language's name — a translated name becomes `Reviewed`, the source " +
                "name stays `Source`, a language without a name gets one; `shopSearchTerm` (1–80 chars plain text) or " +
                "`removeShopSearchTerm`. `typicalPack` (a single amount above 0 in a real unit) or `removeTypicalPack`. " +
                "`approve` marks every given term (for a given language without a term, its existing term) and the new or " +
                "existing pack `reviewed`; without it new terms and packs are `draft`. At least one part must ask for " +
                "something. Synonyms are never touched. Product search and the queue show new names at once. Optional " +
                "`lang` (default the request language) picks `name`/`shopSearchTerm` of the response; `terms` has every " +
                "language. 404 unknown product; 409 `code` = `product-translation-missing` when a term is set for a " +
                "language with no name and none is given. Audited (`products.names-updated` with per-language old/new " +
                "names; `products.shop-hints-reviewed` for terms, pack, approve).");
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
