using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Admin.Allergens;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Allergens (allergen labelling, Phase 1): the review queue (<c>/admin/allergens</c>), the grouped code list
/// (<c>/admin/allergens/codes</c>), the confirmation (<c>/admin/products/{id}/allergens</c>) and the page-at-once
/// confirmation (<c>POST /admin/allergens/confirm</c>). Admin and above: the
/// <c>admin</c> policy (Admin signed in with TOTP) guards the group and every handler checks again. Every confirmation is
/// audited. Responses are <c>no-store</c>. Not behind the launch switch. AI drafts are visible here only, never to users.
/// </summary>
internal static class AdminAllergenEndpoints
{
    public static RouteGroupBuilder MapAdminAllergens(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var admin = v1.MapGroup("/admin")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/allergens", async Task<Results<Ok<AllergenReviewPageResponse>, ValidationProblem>> (
                [FromQuery(Name = "status"), EnumParameter(typeof(AllergenReviewStatusFilter))] string? status,
                [FromQuery(Name = "confidence"), EnumParameter(typeof(AllergenConfidenceFilter))] string? confidence,
                [FromQuery(Name = "q")] string? q,
                [FromQuery(Name = "sort"), EnumParameter(typeof(AllergenReviewSort))] string? sort,
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                GetAllergenReviewPageHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedStatus = EnumParameter.Parse<AllergenReviewStatusFilter>(status, "status", errors);
                var parsedConfidence = EnumParameter.Parse<AllergenConfidenceFilter>(confidence, "confidence", errors);
                var parsedSort = EnumParameter.Parse<AllergenReviewSort>(sort, "sort", errors);
                if (EnumParameter.Problem(
                        context,
                        errors,
                        ("status", typeof(AllergenReviewStatusFilter)),
                        ("confidence", typeof(AllergenConfidenceFilter)),
                        ("sort", typeof(AllergenReviewSort))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new AllergenReviewQueueQuery(parsedStatus, parsedConfidence, q, parsedSort, page, pageSize);
                if (await ValidationFilter<AllergenReviewQueueQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListAllergenReview")
            .WithSummary("Allergen review queue (Admin)")
            .WithDescription(
                "Catalogue products for the allergen review. `status`: `all` (default), `unclassified`, `suggested`, " +
                "`confirmed` or `pending` (not confirmed yet). `confidence`: `any` (default), `low` or `high` (the AI " +
                "draft's confidence; rows without a draft note are excluded by `low`/`high`). `q` (max 100 chars plain " +
                "text) searches the name in any language and the external id. `sort`: `usage` (default, most recipe " +
                "ingredient lines first) or `lowFirst` (low-confidence drafts first, then by usage). Paged: `page`, " +
                "`pageSize` 1–100 (default 25). Each row has the names in every language, `usageCount`, the stored " +
                "`allergens` codes (the AI draft when `suggested`), `status`, `draftConfidence`, `draftReason` and " +
                "`reviewedAt`. Users only ever see `confirmed` allergens.");

        admin.MapGet("/allergens/codes", Ok<AllergenCodesResponse> (GetAllergenCodesHandler handler) =>
                TypedResults.Ok(handler.Handle()))
            .WithName("GetAllergenCodes")
            .WithSummary("Allergen codes for the review editor (Admin)")
            .WithDescription(
                "The allergen codes in display order, grouped: the 14 EU Annex II `categories`, the gluten `cereals` and " +
                "the tree `nuts`. A cereal code implies `gluten`, a nut code implies `nuts`; `gluten` needs a cereal and " +
                "`nuts` needs a nut. The UI translates the codes.");

        admin.MapPut("/products/{id:guid}/allergens", async Task<Results<Ok<AllergenReviewRowDto>, ValidationProblem>> (
                Guid id,
                ConfirmProductAllergensRequest body,
                ConfirmProductAllergensHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<ConfirmProductAllergensRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new ConfirmProductAllergensCommand(id, body);
                if (await ValidationFilter<ConfirmProductAllergensCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ConfirmProductAllergens")
            .WithSummary("Confirm a product's allergens (Admin)")
            .WithDescription(
                "`allergens` (required): every code the generic product contains (see `GET /admin/allergens/codes`); an " +
                "empty list confirms \"none of the 14\". Unknown codes are rejected (400). A cereal adds `gluten` and a " +
                "nut adds `nuts`; `gluten` without a cereal or `nuts` without a nut is rejected (400). Stored as " +
                "`confirmed` with the reviewer and time; the AI draft note is kept. The in-memory catalogue is updated at " +
                "once. 404 unknown product. Audited (`products.allergens-reviewed`: old and new codes, status before). " +
                "Returns the product's review row afterwards.");

        admin.MapPost("/allergens/confirm", async Task<Results<Ok<ConfirmProductAllergensBulkResponse>, ValidationProblem>> (
                ConfirmProductAllergensBulkRequest body,
                ConfirmProductAllergensBulkHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<ConfirmProductAllergensBulkRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .WithName("ConfirmProductAllergensBulk")
            .WithSummary("Confirm a page of products' allergens (Admin)")
            .WithDescription(
                "`items` (required, 1–100, each `productId` at most once): per product, `allergens` with exactly the " +
                "rules of `PUT /admin/products/{id}/allergens` (empty list = none of the 14; unknown codes, `gluten` " +
                "without a cereal or `nuts` without a nut are rejected). Any invalid item rejects the whole request (400, " +
                "keys like `items[3].allergens`) before anything is stored. Each product is then confirmed like the single " +
                "endpoint (in-memory catalogue updated, one `products.allergens-reviewed` audit row per product with " +
                "`bulk: true`, written in the same commit). A product without an AI draft (`unclassified` at write " +
                "time) is never confirmed in bulk: it is skipped (nothing stored, no audit row) and returned in " +
                "`notDrafted`; confirm it on its own with `PUT /admin/products/{id}/allergens`. Unknown product ids are " +
                "skipped and returned in `notFound`. Neither is an error. Returns the confirmed review rows in request " +
                "order (`notFound` and `notDrafted` in request order too).");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
