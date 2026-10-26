using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Admin.Catalogue;
using FridgeFork.Application.Admin.GoLive;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Phase 2 admin review: the queue, the recipe review page, translation edits (with <c>If-Match</c>), course and
/// cuisine confirmation, bulk approve / unapprove with a confirmed count, undo of a batch, the catalogue reload and
/// the go-live status. The <c>admin</c> policy (Admin role signed in with TOTP) guards the group and every handler
/// checks the role again. Admin actions are audited. Responses are <c>no-store</c>. Not behind the launch switch.
/// </summary>
internal static class AdminEndpoints
{
    public const string AdminTag = "Admin";

    public static RouteGroupBuilder MapAdminReview(this RouteGroupBuilder v1)
    {
        var admin = v1.MapGroup("/admin")
            .WithTags(AdminTag)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        var reviewers = admin.MapGroup(string.Empty).RequireAuthorization(AuthPolicies.Admin);

        reviewers.MapGet("/review-queue", async Task<Results<Ok<ReviewQueueResponse>, ValidationProblem>> (
                [AsParameters] ReviewQueueParameters parameters,
                GetReviewQueueHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = parameters.ToRequest(errors);
                if (EnumParameter.Problem(context, errors, ReviewQueueParameters.EnumParameters) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<ReviewQueueRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("GetReviewQueue")
            .WithSummary("The review queue of catalogue translations")
            .WithDescription(
                "Paged (`page`, `pageSize` 1–100, default 25), ordered by Bulgarian title. Filters: `reviewLang` (en/fi; " +
                "the language `status` applies to), `status`, `course`, `cuisine`, `classification`, `search` (any " +
                "title or the slug, accent-insensitive). `counts` are translations per status over every filter except " +
                "`status`: the tab numbers and the `expectedCount` for approving everything matching.");

        reviewers.MapGet("/recipes/{id:guid}", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem, ProblemHttpResult>> (
                Guid id,
                GetAdminRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AdminRecipeQuery(id);
                if (await ValidationFilter<AdminRecipeQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(query, cancellationToken);
                return recipe is null ? Problems.NotFound(context, ProblemMessages.TitleRecipeNotFound) : TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminRecipe")
            .WithSummary("A catalogue recipe for review")
            .WithDescription(
                "The Bulgarian source beside the EN/FI translations, with ingredient lines (product names per language " +
                "and their status), notes and steps. Each translation has the `etag` to send as `If-Match` when saving.");

        reviewers.MapPut("/recipes/{id:guid}/translations/{lang}", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [EnumParameter(typeof(Language))] string lang,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                SaveTranslationRequest body,
                SaveTranslationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var language = EnumParameter.Parse<Language>(lang, "lang", errors);
                if (EnumParameter.Problem(context, errors, ("lang", typeof(Language))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var command = new SaveTranslationCommand(id, language ?? Language.Bg, ifMatch, body);
                if (await ValidationFilter<SaveTranslationCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                if (recipe.Translations.FirstOrDefault(t => t.Lang == command.Lang) is { } saved)
                {
                    context.Response.Headers.ETag = saved.Etag;
                }

                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("SaveRecipeTranslation")
            .WithSummary("Edit (and optionally approve) an EN or FI translation")
            .WithDescription(
                "Requires `If-Match` with the translation's `etag` (missing: 428; stale: 412 — reload and redo the edit). " +
                "Replaces title and description; `steps`, `ingredientNotes` and `productNames` change only the entries " +
                "listed (a blank note deletes it). With `approve: true` the translation becomes reviewed, its draft " +
                "product names are approved and the course and cuisine are confirmed. Returns the recipe; the new " +
                "`ETag` header is the saved translation's.");

        reviewers.MapPatch("/recipes/{id:guid}", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                ConfirmClassificationRequest body,
                ConfirmClassificationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ConfirmClassificationCommand(id, body);
                if (await ValidationFilter<ConfirmClassificationCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ConfirmRecipeClassification")
            .WithSummary("Set and confirm a recipe's course and cuisine")
            .WithDescription("Sets `course` and `cuisine` (a lower-case code such as `bulgarian`) and marks them confirmed. Returns the recipe.");

        reviewers.MapPost("/translations/preview", async (
                ApprovalPreviewRequest request,
                PreviewApprovalHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<ApprovalPreviewRequest>()
            .WithName("PreviewTranslationApproval")
            .WithSummary("Count what a bulk approve or unapprove would change")
            .WithDescription("The number to show in the confirmation dialog and to send back as `expectedCount`. Read-only.");

        reviewers.MapPost("/translations/approve", async (
                ApprovalRequest request,
                ApproveTranslationsHandler handler,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(request, cancellationToken)))
            .WithValidation<ApprovalRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ApproveTranslations")
            .WithSummary("Approve draft translations in bulk (one undoable batch)")
            .WithDescription(
                "`scope`: `selection` (`recipeIds`, up to 500), `filter` (everything matching `filter`) or `all`; `langs`: " +
                "en, fi or both. `expectedCount` is the count the admin confirmed: when the server counts differently " +
                "nothing changes and the answer is 409 `count-mismatch` with `expectedCount` and `actualCount`. Draft " +
                "product names of the approved recipes are approved too, and their course and cuisine confirmed. The " +
                "public catalogue updates at once. Undo with `POST /admin/approval-batches/{batchId}/undo`.");

        reviewers.MapPost("/translations/unapprove", async Task<Results<Ok<ApprovalResultResponse>, ValidationProblem>> (
                ApprovalRequest request,
                UnapproveTranslationsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UnapproveCommand(request);
                if (await ValidationFilter<UnapproveCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UnapproveTranslations")
            .WithSummary("Put reviewed translations back to draft")
            .WithDescription(
                "Same body as approve (selection up to 90 recipes). Their recipes leave the public catalogue at once. " +
                "409 `count-mismatch` when the count differs from `expectedCount`.");

        reviewers.MapPost("/approval-batches/{batchId:guid}/undo", async Task<Results<Ok<ApprovalResultResponse>, ValidationProblem>> (
                Guid batchId,
                UndoApprovalBatchHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = new UndoBatchRequest(batchId);
                if (await ValidationFilter<UndoBatchRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UndoApprovalBatch")
            .WithSummary("Undo a bulk approval")
            .WithDescription(
                "Translations still in the batch go back to draft (`count` may be lower than the batch's when some were " +
                "edited since). 404 unknown batch; 409 with `code` = `batch-already-undone`.");

        reviewers.MapPost("/catalogue/reload", async (ReloadCatalogueHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("ReloadCatalogue")
            .WithSummary("Reload the in-memory catalogue index")
            .WithDescription("Re-reads every recipe and product (after an importer run). Approvals update the index on their own.");

        admin.MapGet("/go-live-status", async (GetGoLiveStatusHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .RequireAuthorization(AuthPolicies.AdminOrOpsKey)
            .WithName("GetGoLiveStatus")
            .WithSummary("Review progress and the launch gate")
            .WithDescription(
                "Reviewed vs total per language, approvals per week (last 8 weeks), the 4-week pace and the estimated " +
                "finish date. `launchGateMet` is true when every EN and FI translation is reviewed. Admins, or the deploy " +
                "pipeline with the `X-Ops-Key` header.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }

    /// <summary>Query string of <c>GET /admin/review-queue</c>.</summary>
    internal readonly record struct ReviewQueueParameters(
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize,
        [FromQuery(Name = "reviewLang"), EnumParameter(typeof(Language))] string? ReviewLang,
        [FromQuery(Name = "status"), EnumParameter(typeof(TranslationStatus))] string? Status,
        [FromQuery(Name = "course"), EnumParameter(typeof(Course))] string? Course,
        [FromQuery(Name = "cuisine")] string? Cuisine,
        [FromQuery(Name = "classification"), EnumParameter(typeof(ClassificationStatus))] string? Classification,
        [FromQuery(Name = "search")] string? Search)
    {
        public static readonly (string Name, Type EnumType)[] EnumParameters =
        [
            ("reviewLang", typeof(Language)),
            ("status", typeof(TranslationStatus)),
            ("course", typeof(Course)),
            ("classification", typeof(ClassificationStatus)),
        ];

        /// <summary>The request; unknown enum values are recorded in <paramref name="errors"/>.</summary>
        public ReviewQueueRequest ToRequest(IDictionary<string, string[]> errors) => new(
            Page,
            PageSize,
            EnumParameter.Parse<Language>(ReviewLang, "reviewLang", errors),
            EnumParameter.Parse<TranslationStatus>(Status, "status", errors),
            EnumParameter.Parse<Course>(Course, "course", errors),
            Cuisine,
            EnumParameter.Parse<ClassificationStatus>(Classification, "classification", errors),
            Search);
    }
}
