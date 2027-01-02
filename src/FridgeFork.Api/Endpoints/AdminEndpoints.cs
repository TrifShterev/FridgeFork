using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Admin.Catalogue;
using FridgeFork.Application.Admin.GoLive;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin: the review queue, recipe management (list/search, read, create, full update, soft delete, restore, photo upload
/// and removal), translation
/// edits (with <c>If-Match</c>), course and cuisine confirmation, bulk approve / unapprove with a confirmed count, undo
/// of a batch, the catalogue reload and the go-live status. The <c>admin</c> policy (Admin role signed in with TOTP) guards the group and every handler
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
                "title or the slug, accent-insensitive), `minMinutes`/`maxMinutes` (inclusive total cooking time, " +
                "1–1440; with either set, recipes with unknown time are left out). `counts` are translations per status over every filter except " +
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
                if (recipe is null)
                {
                    return Problems.NotFound(context, ProblemMessages.TitleRecipeNotFound);
                }

                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminRecipe")
            .WithSummary("A recipe with everything needed to edit it")
            .WithDescription(
                "Any origin, soft-deleted recipes included (`deletedAt`). Every field, `sourceLang` (the language with " +
                "status `source`: bg for the catalogue, the author's language for a user recipe) beside the other " +
                "translations (status, reviewer), ingredient lines (product names per language and their status), " +
                "notes and steps in every language. Two kinds of entity tags: the recipe `etag` (also the `ETag` " +
                "header) is the `If-Match` for `PUT`, `DELETE` and restore; each translation's `etag` is the `If-Match` " +
                "for `PUT /admin/recipes/{id}/translations/{lang}`.");

        MapRecipeManagement(reviewers);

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
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SaveRecipeTranslation")
            .WithSummary("Edit (and optionally approve) a translation, at any time")
            .WithDescription(
                "Any language except the recipe's `sourceLang` (bg for the catalogue; the author's language for a user " +
                "recipe, whose other languages are machine translations): 400 `lang` for the source, which is edited with " +
                "`PUT /admin/recipes/{id}`. " +
                "Requires `If-Match` with the translation's `etag` (missing: 428; stale: 412 — reload and redo the edit). " +
                "Replaces title and description; `steps`, `ingredientNotes` and `productNames` change only the entries " +
                "listed (a blank note deletes it). With `approve: true` the translation becomes reviewed, its draft " +
                "product names are approved and the course and cuisine are confirmed. A **reviewed** translation can be " +
                "corrected too: it stays reviewed, `reviewedBy`/`reviewedAt` become this admin and now, and it leaves its " +
                "approval batch (undoing the batch no longer reverts it). Audited with the status before and after. " +
                "409 `recipe-deleted` for a soft-deleted recipe; 409 `translation-is-source` if the row became the source " +
                "while saving (a race). Returns the recipe; the new `ETag` header is the saved " +
                "translation's (the recipe `etag` in the body changes too).");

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

        MapUserManagement(admin.MapGroup("/users").RequireAuthorization(AuthPolicies.Admin));

        admin.MapGet("/go-live-status",async (GetGoLiveStatusHandler handler, CancellationToken cancellationToken) =>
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

    /// <summary>
    /// Recipe management over every recipe in the database: list/search, create, full update, soft delete and
    /// restore. Writes need the recipe <c>etag</c> as <c>If-Match</c> (428 missing, 412 stale) and refresh the
    /// catalogue index; each is audited by its store.
    /// </summary>
    private static void MapRecipeManagement(RouteGroupBuilder reviewers)
    {
        reviewers.MapGet("/recipes", async Task<Results<Ok<AdminRecipeListResponse>, ValidationProblem>> (
                [AsParameters] AdminRecipeListParameters parameters,
                SearchAdminRecipesHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = parameters.ToRequest(errors);
                if (EnumParameter.Problem(context, errors, AdminRecipeListParameters.EnumParameters) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<AdminRecipeListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken));
            })
            .WithName("ListAdminRecipes")
            .WithSummary("Search and page every recipe")
            .WithDescription(
                "Every recipe in the database, whatever its origin, visibility or translation statuses (soft-deleted ones " +
                "with `deleted=include|only`). `q` (max 100 chars) matches the slug, the title in any language, or the " +
                "name of a product used by an ingredient line; accent- and case-insensitive. Filters: `origin`, " +
                "`visibility`, `course`, `cuisine`, `difficulty`, `classification`, and per language `bgStatus`/" +
                "`enStatus`/`fiStatus` (`source`, `draft`, `reviewed`, `machine`, or `missing` = no translation), " +
                "`minMinutes`/`maxMinutes` (inclusive total cooking time, 1–1440; with either set, recipes with unknown " +
                "time are left out). `sort` " +
                "(default `updatedDesc`; title sorts use the request language). Paged: `page`, `pageSize` 1–100 " +
                "(default 25). `title` is in the request language (`?lang=`), falling back to Bulgarian.");

        reviewers.MapPost("/recipes", async Task<Results<Created<AdminRecipeResponse>, ValidationProblem>> (
                AdminRecipeWriteRequest body,
                CreateAdminRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AdminRecipeWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(body, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/recipes/{recipe.Id}", recipe);
            })
            .WithName("CreateAdminRecipe")
            .WithSummary("Create a recipe")
            .WithDescription(
                "An admin-authored recipe (origin `catalogue` without an import id, so imports never touch it). Needs the " +
                "`bg` translation (the source); `en`/`fi` are drafts unless `approve: true` (then reviewed by you). Every " +
                "step has a text for exactly the languages in `translations`. Products must exist (pick them with " +
                "`GET /products`). `visibility` defaults to `public` (`pending`/`rejected`: 400). The slug is built from the Bulgarian title and made " +
                "unique. Plain text only. Returns 201 with `Location`, the recipe and its `ETag`.");

        reviewers.MapPut("/recipes/{id:guid}", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                AdminRecipeWriteRequest body,
                UpdateAdminRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AdminRecipeWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateAdminRecipeCommand(id, ifMatch, body);
                if (await ValidationFilter<UpdateAdminRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("UpdateAdminRecipe")
            .WithSummary("Replace a recipe's content")
            .WithDescription(
                "Any origin. Requires `If-Match` with the recipe `etag` (missing: 428; stale: 412 — reload; it changes " +
                "whenever the recipe or any translation changes). Same body as create; ingredient lines and steps are " +
                "replaced as a whole (new ingredient ids). Every existing language must be sent (translations cannot be " +
                "removed). Statuses after the edit: the stored `sourceLang` stays `source` (also for a user recipe written " +
                "in en or fi); `reviewed` stays reviewed and is re-stamped with you when its text changed; " +
                "`draft`/`machine` stay unless `approve`; a new language is a draft (catalogue) or machine (web/user) " +
                "unless `approve`. Changing course or cuisine confirms the classification. `visibility` null or the " +
                "current value keeps it; `pending`/`rejected` are never a new value, and a pending or rejected user " +
                "recipe keeps its visibility (400 otherwise; publish it with `POST /admin/submissions/{id}/approve`). " +
                "Origin, author, slug and photo are kept; a user recipe's daily submission count is not touched. 409 " +
                "`recipe-deleted` for a soft-deleted recipe. Audited with the changed fields and statuses before/after. " +
                "Returns the recipe and its new `ETag`.");

        reviewers.MapDelete("/recipes/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                DeleteAdminRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new AdminRecipeStateCommand(id, ifMatch);
                if (await ValidationFilter<AdminRecipeStateCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("DeleteAdminRecipe")
            .WithSummary("Soft-delete a recipe")
            .WithDescription(
                "Requires `If-Match` with the recipe `etag`. The recipe disappears from suggestions, menus, the recipe page, " +
                "the review queue and the go-live counts at once, but nothing is erased: saved recipes and saved menus " +
                "keep their rows (hidden while deleted), imports never bring it back, and `POST " +
                "/admin/recipes/{id}/restore` undoes it. 409 `recipe-already-deleted`. Audited. 204 on success.");

        reviewers.MapPost("/recipes/{id:guid}/restore", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                RestoreAdminRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new AdminRecipeStateCommand(id, ifMatch);
                if (await ValidationFilter<AdminRecipeStateCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("RestoreAdminRecipe")
            .WithSummary("Restore a soft-deleted recipe")
            .WithDescription(
                "Requires `If-Match` with the recipe `etag` (from `GET /admin/recipes/{id}`). 409 `recipe-not-deleted`. " +
                "Audited. Returns the recipe and its new `ETag`.");

        // The form is read by hand, after authorization: binding IFormFile would make routing answer 415 to a
        // non-multipart body before the admin policy had run (guests must get 401, non-admins 403).
        reviewers.MapPut("/recipes/{id:guid}/photo", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem, ProblemHttpResult>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                UploadAdminRecipePhotoHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (!context.Request.HasFormContentType)
                {
                    return Problems.Create(
                        context,
                        StatusCodes.Status415UnsupportedMediaType,
                        ProblemTypes.UnsupportedMediaType,
                        ProblemMessages.TitleUnsupportedMediaType);
                }

                IFormCollection form;
                try
                {
                    form = await context.Request.ReadFormAsync(cancellationToken);
                }
                catch (InvalidDataException)
                {
                    // Over the multipart limits (what form binding answered with 413).
                    return Problems.Create(
                        context,
                        StatusCodes.Status413PayloadTooLarge,
                        ProblemTypes.PayloadTooLarge,
                        ProblemMessages.TitlePayloadTooLarge,
                        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "image-too-large" });
                }

                var file = form.Files.GetFile(RecipePhotoFileField);
                await using var content = file?.OpenReadStream() ?? Stream.Null;
                var command = new UploadAdminRecipePhotoCommand(
                    id,
                    ifMatch,
                    content,
                    file?.Length ?? 0,
                    FormText(form, RecipePhotoCreditField),
                    FormText(form, RecipePhotoCreditUrlField));
                if (await ValidationFilter<UploadAdminRecipePhotoCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRecipePhotoRequestBytes))
            // Keep the upload in memory (at most 6 MB): it is never spooled to a temp file.
            .WithFormOptions(
                multipartBodyLengthLimit: MaxRecipePhotoRequestBytes,
                memoryBufferThreshold: (int)MaxRecipePhotoRequestBytes)
            .RequireRateLimiting(RateLimits.Upload)
            .AddOpenApiOperationTransformer(OpenApiTransformers.MultipartFileBody(
                RecipePhotoFileField,
                new MultipartTextField(
                    RecipePhotoCreditField,
                    UploadAdminRecipePhotoCommandValidator.MaxCreditLength,
                    "Optional credit name shown with the photo (one line; blank = none)."),
                new MultipartTextField(
                    RecipePhotoCreditUrlField,
                    UploadAdminRecipePhotoCommandValidator.MaxCreditUrlLength,
                    "Optional credit link: an absolute https URL. Only together with `credit`.")))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("UploadAdminRecipePhoto")
            .WithSummary("Upload or replace a recipe's photo")
            .WithDescription(
                "Admin and SuperAdmin (signed in with TOTP); any recipe origin. `multipart/form-data` with the photo in " +
                "the field `file`: JPEG, PNG or WebP (checked by its signature, not its name or type), at most 5 MB and 50 " +
                "megapixels. Optional text fields: `credit` (the credit name, at most 50 characters, one line; blank = " +
                "none) and `creditUrl` (an absolute https link, at most 400 characters; only with `credit`, otherwise 400). " +
                "Requires `If-Match` with the recipe `etag` (missing: 428; stale: 412 — reload). The photo is re-encoded " +
                "(EXIF and GPS removed, longest edge 1,200 px, WebP) under a new random URL and replaces any current photo " +
                "(stock or uploaded); the previous file is deleted. An uploaded photo (`imageSource` = `uploaded`) is never " +
                "replaced by the stock-photo search. The recipe's other fields, translations and `adminEditedAt` are not " +
                "changed. Errors: 400 `validation` (no or empty file, bad credit), 404, 409 `recipe-deleted`, 412, 413 " +
                "`code` = `image-too-large`, 415 `code` = `unsupported-image` or `invalid-image` (415 without a `code` for a body that is " +
                "not `multipart/form-data`), 428, 429 (20 uploads an hour). Audited (`recipes.photo.set`). Returns the " +
                "recipe (`imageUrl`, `imageSource`, `imageCredit`, `imageCreditUrl`) and its new `ETag`.");

        reviewers.MapDelete("/recipes/{id:guid}/photo", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                RemoveAdminRecipePhotoHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new AdminRecipeStateCommand(id, ifMatch);
                if (await ValidationFilter<AdminRecipeStateCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithName("RemoveAdminRecipePhoto")
            .WithSummary("Remove a recipe's photo")
            .WithDescription(
                "Admin and SuperAdmin (signed in with TOTP); any photo source (stock, imported or uploaded). Requires " +
                "`If-Match` with the recipe `etag` (missing: 428; stale: 412). Clears the photo and its credit and resets " +
                "the photo search, so the stock-photo search may give the recipe a stock photo again later; the file is " +
                "deleted. 409 `recipe-has-no-photo` when there is none, 409 `recipe-deleted` for a soft-deleted recipe. " +
                "Audited (`recipes.photo.remove`). Returns the recipe (`imageSource` = `none`) and its new `ETag`.");
    }

    /// <summary>The photo upload request limit: the 5 MB file plus multipart overhead. The file itself is checked against 5 MB.</summary>
    public const long MaxRecipePhotoRequestBytes = 6 * 1024 * 1024;

    /// <summary>The multipart field that carries the recipe photo.</summary>
    public const string RecipePhotoFileField = "file";

    /// <summary>The optional multipart field with the photo credit name.</summary>
    public const string RecipePhotoCreditField = "credit";

    /// <summary>The optional multipart field with the photo credit link.</summary>
    public const string RecipePhotoCreditUrlField = "creditUrl";

    /// <summary>A form text field's value: the first value when the field was sent, else null.</summary>
    private static string? FormText(IFormCollection form, string name) =>
        form.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

    /// <summary>
    /// User management, Admin and above (the <c>admin</c> policy: Admin signed in with TOTP; every handler checks again,
    /// with the target rules: an Admin manages accounts below Admin, the SuperAdmin also Admin accounts, restores and
    /// erases). SuperAdmin accounts are never created or changed here (importer only). Audited.
    /// </summary>
    private static void MapUserManagement(RouteGroupBuilder users)
    {
        users.MapGet(string.Empty, async Task<Results<Ok<AdminUserListResponse>, ValidationProblem>> (
                [AsParameters] AdminUserListParameters parameters,
                ListUsersHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = parameters.ToRequest(errors);
                if (EnumParameter.Problem(context, errors, ("role", typeof(RoleLevel)), ("requestedPlan", typeof(PlanRequestFilter)), ("status", typeof(UserStatusFilter))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<AdminUserListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListUsers")
            .WithSummary("List accounts (Admin)")
            .WithDescription(
                "Admin and above. Ordered by e-mail. `status` = `active` (default: not soft-deleted), `deleted` or `all`; " +
                "`deletedAt` is set on soft-deleted accounts. `q` (max 100 chars) matches e-mail or display name (contains, case-insensitive). " +
                "`role` = `user`, `pro`, `premium`, `admin` or `superAdmin` keeps accounts whose stored level is exactly that. " +
                "`requestedPlan` = `any`, `proMonthly`, `proYearly`, `premiumMonthly` or `premiumYearly` keeps accounts with a " +
                "pending plan request " +
                "(`requestedPlan`, `planRequestedAt` on each item; grant it with `PUT /admin/users/{id}/role`). " +
                "`organizationId` keeps the members of one organization (company); each item has `organizationId`, " +
                "`organizationName` and `isCompanyAdmin` (Owners are managed by the SuperAdmin only). " +
                "Paged: `page`, `pageSize` 1–100 (default 25). `roleLevel` is the stored level: a `pro` or `premium` whose " +
                "`proExpiresAt` has passed gets User features until renewed.");

        users.MapGet("/{id:guid}", async Task<Results<Ok<AdminUserDto>, ValidationProblem, ProblemHttpResult>> (
                Guid id,
                GetUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AdminUserQuery(id);
                if (await ValidationFilter<AdminUserQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return await handler.HandleAsync(query, cancellationToken) is { } user
                    ? TypedResults.Ok(user)
                    : Problems.NotFound(context);
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetUser")
            .WithSummary("One account (Admin)")
            .WithDescription("Admin and above. The same fields as the list (active or soft-deleted). 404 for an unknown id.");

        users.MapPost(string.Empty, async Task<Results<Created<AdminUserDto>, ValidationProblem>> (
                CreateUserRequest body,
                CreateUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CreateUserRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var user = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/users/{user.Id}", user);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateUser")
            .WithSummary("Create a User, Pro, Premium or Admin account (Admin)")
            .WithDescription(
                "`role`: `user`, `pro` or `premium`; `admin` only for the SuperAdmin (403 `code` = `role-not-assignable` " +
                "otherwise; SuperAdmin accounts are created only with the importer). The e-mail is " +
                "the sign-in name and counts as confirmed. `password` (10–128 characters, the password policy applies; " +
                "400 on `password` when it is rejected) is never echoed, logged or audited. `proExpiresAt` only with " +
                "`pro` or `premium` (in the future; null = no expiry). `countryCode` (optional, two letters) is stored as the " +
                "profile country and sets the price region once (`BG` → `bulgaria`, else `europe`). New admins enrol an authenticator at their first sign-in. " +
                "409 `email-taken`. Audited (`users.create`). Returns 201 with `Location` and the account.");

        users.MapPut("/{id:guid}/role", async Task<Results<Ok<AdminUserDto>, ValidationProblem>> (
                Guid id,
                ChangeUserRoleRequest body,
                ChangeUserRoleHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ChangeUserRoleCommand(id, body);
                if (await ValidationFilter<ChangeUserRoleCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeUserRole")
            .WithSummary("Change an account's role (Admin)")
            .WithDescription(
                "`role`: `user`, `pro` or `premium`; `admin` only for the SuperAdmin (403 `code` = `role-not-assignable`). " +
                "`proExpiresAt` only with `pro` or `premium` (in the future; null = no expiry; any other role clears it; an " +
                "expired Premium falls back to User, like an expired Pro). Granting `pro` or `premium` to an account with a " +
                "pending plan request clears the request and, without `proExpiresAt`, uses the requested period (+1 month / " +
                "+1 year). 403 `code` = `cannot-manage-self` for your own account, `user-not-manageable` for an account at " +
                "or above your reach (an Admin manages accounts below Admin; the SuperAdmin also Admins, never a " +
                "SuperAdmin); 404 unknown id; 409 `code` = `user-deleted` for a soft-deleted account (restore it first). " +
                "A company member (`organizationId` set) never gets `admin` (409 `code` = `company-member-not-promotable`) nor " +
                "a `proExpiresAt` (400); an Owner is managed by the SuperAdmin only (403 `user-not-manageable` for an Admin). " +
                "Every session of the account ends at once (it signs in again with the new role). Audited " +
                "(`auth.role-changed`, levels before and after). Returns the account.");

        users.MapPut("/{id:guid}/price-region", async Task<Results<Ok<AdminUserDto>, ValidationProblem>> (
                Guid id,
                SetUserPriceRegionRequest body,
                SetUserPriceRegionHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new SetUserPriceRegionCommand(id, body);
                if (await ValidationFilter<SetUserPriceRegionCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetUserPriceRegion")
            .WithSummary("Change an account's price region (Admin)")
            .WithDescription(
                "`region`: `europe` or `bulgaria`: the price list `GET /plans` and the next checkout use for this account " +
                "(set once at registration from the sign-up country; a profile country edit never changes it). A running " +
                "subscription keeps the price it was bought at; sessions are not touched. Same target rules as the role " +
                "change: 403 `code` = `cannot-manage-self` for your own account, `user-not-manageable` for an account at or " +
                "above your reach or an Owner (SuperAdmin only); 404 unknown id; 409 `code` = `user-deleted` for a " +
                "soft-deleted account. The same region changes nothing. Audited (`users.price-region`, before and after). " +
                "Returns the account.");

        users.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                SoftDeleteUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UserActionCommand(id);
                if (await ValidationFilter<UserActionCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SoftDeleteUser")
            .WithSummary("Soft-delete an account (Admin)")
            .WithDescription(
                "The account keeps its data but can no longer sign in by any path (password, 2FA, refresh, password reset, " +
                "SMS, Google / Facebook / Apple), and every session ends at once. It is listed with `status=deleted` and has " +
                "`deletedAt`. Same target rules as the role change (403 `cannot-manage-self` / `user-not-manageable`). " +
                "409 `code` = `last-owner-with-subscription`: the last Owner of a company whose Business subscription runs; make " +
                "another user the Owner first. " +
                "A personal plan that renews is stopped first: it ends with the paid period (a free trial without a charge; after " +
                "a failed payment at once), nothing is refunded, and the user gets an e-mail. 502 `payment-provider-error`: the " +
                "renewal could not be stopped and nothing is deleted; try again later. " +
                "Idempotent (204 again for a deleted account; it stops a plan that still renews, without an e-mail). 404 unknown " +
                "id. Audited (`users.soft-delete`). 204.");

        users.MapPost("/{id:guid}/restore", async Task<Results<Ok<AdminUserDto>, ValidationProblem>> (
                Guid id,
                RestoreUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UserActionCommand(id);
                if (await ValidationFilter<UserActionCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .RequireAuthorization(AuthPolicies.SuperAdmin)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RestoreUser")
            .WithSummary("Restore a soft-deleted account (SuperAdmin)")
            .WithDescription(
                "SuperAdmin only (403 below). Clears the delete and the lockout: the account can sign in again (its " +
                "sessions stay ended). A plan that the deletion stopped runs until the end of the paid period; the customer can " +
                "turn the renewal back on. Never on a SuperAdmin or your own account (403). Idempotent: an active account is " +
                "returned unchanged. 404 unknown id. Audited (`users.restore`). Returns the account.");

        users.MapDelete("/{id:guid}/permanent", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                EraseUserHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UserActionCommand(id);
                if (await ValidationFilter<UserActionCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .RequireAuthorization(AuthPolicies.SuperAdmin)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("EraseUser")
            .WithSummary("Permanently erase a soft-deleted account (SuperAdmin)")
            .WithDescription(
                "SuperAdmin only (403 below). Only a soft-deleted account: 409 `code` = `user-not-deleted` otherwise. An " +
                "account with review history (approval batches) cannot be erased: 409 `code` = `user-has-admin-history`. " +
                "An Owner of a company whose Business subscription runs cannot be erased while it has no other live Owner: 409 " +
                "`code` = `last-owner-with-subscription`; otherwise their users go to the longest-serving Owner. " +
                "A personal plan that still renews is stopped first, as for the soft delete but without an e-mail; 502 " +
                "`payment-provider-error`: that failed and nothing is erased. Payments, refunds and contracts are kept. " +
                "In one transaction: public recipes the user wrote stay in the catalogue without an author, their other " +
                "recipes are deleted, and the account with its saves, shopping list, fridge, scans, sessions and " +
                "submissions is deleted (comments stay without an author). The avatar and deleted recipes' photos are " +
                "removed from storage afterwards. Cannot be undone. Never on a SuperAdmin or your own account (403). 404 " +
                "unknown id. Audited (`users.erase`, no personal data). 204.");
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
        [FromQuery(Name = "search")] string? Search,
        [FromQuery(Name = "minMinutes")] int? MinMinutes,
        [FromQuery(Name = "maxMinutes")] int? MaxMinutes)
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
            Search,
            MinMinutes,
            MaxMinutes);
    }

    /// <summary>Query string of <c>GET /admin/users</c>.</summary>
    internal readonly record struct AdminUserListParameters(
        [FromQuery(Name = "q")] string? Q,
        [FromQuery(Name = "role"), EnumParameter(typeof(RoleLevel))] string? Role,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize,
        [FromQuery(Name = "requestedPlan"), EnumParameter(typeof(PlanRequestFilter))] string? RequestedPlan,
        [FromQuery(Name = "status"), EnumParameter(typeof(UserStatusFilter))] string? Status,
        [FromQuery(Name = "organizationId")] Guid? OrganizationId)
    {
        /// <summary>The request; an unknown <c>role</c>, <c>requestedPlan</c> or <c>status</c> is recorded in <paramref name="errors"/>.</summary>
        public AdminUserListRequest ToRequest(IDictionary<string, string[]> errors) =>
            new(Q, EnumParameter.Parse<RoleLevel>(Role, "role", errors), Page, PageSize,
                EnumParameter.Parse<PlanRequestFilter>(RequestedPlan, "requestedPlan", errors),
                EnumParameter.Parse<UserStatusFilter>(Status, "status", errors),
                OrganizationId);
    }

    /// <summary>Query string of <c>GET /admin/recipes</c>.</summary>
    internal readonly record struct AdminRecipeListParameters(
        [FromQuery(Name = "q")] string? Q,
        [FromQuery(Name = "origin"), EnumParameter(typeof(Origin))] string? Origin,
        [FromQuery(Name = "visibility"), EnumParameter(typeof(Visibility))] string? Visibility,
        [FromQuery(Name = "course"), EnumParameter(typeof(Course))] string? Course,
        [FromQuery(Name = "cuisine")] string? Cuisine,
        [FromQuery(Name = "difficulty"), EnumParameter(typeof(Difficulty))] string? Difficulty,
        [FromQuery(Name = "classification"), EnumParameter(typeof(ClassificationStatus))] string? Classification,
        [FromQuery(Name = "bgStatus"), EnumParameter(typeof(TranslationStateFilter))] string? BgStatus,
        [FromQuery(Name = "enStatus"), EnumParameter(typeof(TranslationStateFilter))] string? EnStatus,
        [FromQuery(Name = "fiStatus"), EnumParameter(typeof(TranslationStateFilter))] string? FiStatus,
        [FromQuery(Name = "deleted"), EnumParameter(typeof(DeletedFilter))] string? Deleted,
        [FromQuery(Name = "sort"), EnumParameter(typeof(AdminRecipeSort))] string? Sort,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize,
        [FromQuery(Name = "minMinutes")] int? MinMinutes,
        [FromQuery(Name = "maxMinutes")] int? MaxMinutes)
    {
        public static readonly (string Name, Type EnumType)[] EnumParameters =
        [
            ("origin", typeof(Origin)),
            ("visibility", typeof(Visibility)),
            ("course", typeof(Course)),
            ("difficulty", typeof(Difficulty)),
            ("classification", typeof(ClassificationStatus)),
            ("bgStatus", typeof(TranslationStateFilter)),
            ("enStatus", typeof(TranslationStateFilter)),
            ("fiStatus", typeof(TranslationStateFilter)),
            ("deleted", typeof(DeletedFilter)),
            ("sort", typeof(AdminRecipeSort)),
        ];

        /// <summary>The request; unknown enum values are recorded in <paramref name="errors"/>.</summary>
        public AdminRecipeListRequest ToRequest(IDictionary<string, string[]> errors) => new(
            Q,
            EnumParameter.Parse<Origin>(Origin, "origin", errors),
            EnumParameter.Parse<Visibility>(Visibility, "visibility", errors),
            EnumParameter.Parse<Course>(Course, "course", errors),
            Cuisine,
            EnumParameter.Parse<Difficulty>(Difficulty, "difficulty", errors),
            EnumParameter.Parse<ClassificationStatus>(Classification, "classification", errors),
            EnumParameter.Parse<TranslationStateFilter>(BgStatus, "bgStatus", errors),
            EnumParameter.Parse<TranslationStateFilter>(EnStatus, "enStatus", errors),
            EnumParameter.Parse<TranslationStateFilter>(FiStatus, "fiStatus", errors),
            EnumParameter.Parse<DeletedFilter>(Deleted, "deleted", errors),
            EnumParameter.Parse<AdminRecipeSort>(Sort, "sort", errors),
            Page,
            PageSize,
            MinMinutes,
            MaxMinutes);
    }
}
