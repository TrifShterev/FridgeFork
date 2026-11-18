using FridgeFork.Api.Http;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// User-submitted recipes: the author's side (<c>/me/recipes</c>, signed-in users) and the admin queue
/// (<c>/admin/submissions</c>, admins with TOTP). Every handler checks the caller again; the author is always the caller
/// from the access token (another user's recipe id answers 404). Responses are <c>no-store</c>. Not behind the launch
/// switch (like the rest of <c>/me</c> and <c>/admin</c>).
/// </summary>
internal static class UserRecipeEndpoints
{
    private const string MeRecipesPath = ApiV1Endpoints.Prefix + "/me/recipes";

    public static RouteGroupBuilder MapUserRecipes(this RouteGroupBuilder v1)
    {
        var recipes = v1.MapGroup("/me/recipes")
            .WithTags(AuthEndpoints.MeTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        recipes.MapGet(string.Empty, async (ListMyRecipesHandler handler, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(context.GetRequestLanguage(), cancellationToken)))
            .WithName("ListMyRecipes")
            .WithSummary("My recipes")
            .WithDescription(
                "The caller's recipes, most recently updated first, each with `status` (`pending` = waiting for approval, " +
                "`public` = approved for everyone, `private` = approved for the author only, `rejected` with " +
                "`moderationNote`), `requestedVisibility` (pending or rejected: the visibility the recipe gets when " +
                "approved, kept through a rejection; public or private: an open change request), " +
                "`canRequestVisibilityChange` (approved with no open request: offer Make private / Make public; never " +
                "for pending or rejected), " +
                "`inKitchen` (in the author's My Kitchen; approved and false: offer Add to My Kitchen with " +
                "`PUT /me/saved-recipes/{id}`, never capped), `moderationNote` (a rejection or a declined request: show it " +
                "whenever present), `translationMissing` (offer " +
                "Retry), `canEdit` (pending or rejected: edit, delete and retry allowed), its languages and `etag`. `title` is " +
                "in the request language when shown, else in the language it was written in. Also the daily-limit usage: " +
                "`submissionsLast24Hours` of `dailyLimit` (new recipes and edits only).");

        recipes.MapPost(string.Empty, async Task<Results<Created<MyRecipeDto>, ValidationProblem>> (
                UserRecipeWriteRequest body,
                SubmitUserRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UserRecipeWriteRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(body, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Created($"{MeRecipesPath}/{recipe.Id}", recipe);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("SubmitMyRecipe")
            .WithSummary("Submit a recipe")
            .WithDescription(
                "Plain text in one language (`lang`: the UI language). The AI detects the language and translates the recipe " +
                "into the two others before anything is stored: a recipe written in bg, en or fi is stored in that language " +
                "(even when it differs from `lang`) with machine translations of the others; any other language answers 422 " +
                "`unsupported-language` with `detectedLanguage` (ISO 639-1, `xx` when unknown) and stores nothing. When the " +
                "translation fails the recipe is stored anyway in `lang` with `translationMissing` = true (retry with " +
                "`POST /me/recipes/{id}/retry-translation`). Products must exist (400 on the line otherwise; pick them with " +
                "`GET /products`). `visibility` = `private` (default) or `public`: what the recipe becomes once approved (400 " +
                "for any other value). The daily limit (`UserRecipes:DailyLimit`, default 10 in any 24 hours; edits and refused " +
                "languages count too) answers 429 `user-recipe-limit` with `limit`. The recipe waits for an admin " +
                "(`status` = `pending`, `requestedVisibility` = the asked visibility); when approved it gets that visibility " +
                "and is added to the author's My Kitchen automatically. Returns 201 with `Location`, the recipe and its `ETag`.");

        recipes.MapGet("/{id:guid}", async Task<Results<Ok<MyRecipeDto>, ValidationProblem>> (
                Guid id,
                GetMyRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new UserRecipeIdCommand(id);
                if (await ValidationFilter<UserRecipeIdCommand>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMyRecipe")
            .WithSummary("One of my recipes, for the edit form")
            .WithDescription(
                "The texts are in the language it was written in (`sourceLang`; send that as `lang` when editing); product " +
                "names in the request language. 404 for an unknown id or another user's recipe. The `etag` (also the `ETag` " +
                "header) is the `If-Match` for `PUT` and `DELETE`.");

        recipes.MapPut("/{id:guid}", async Task<Results<Ok<MyRecipeDto>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                UserRecipeWriteRequest body,
                UpdateUserRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UserRecipeWriteRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateUserRecipeCommand(id, ifMatch, body);
                if (await ValidationFilter<UpdateUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("UpdateMyRecipe")
            .WithSummary("Edit one of my recipes")
            .WithDescription(
                "Only while `pending` or `rejected` (409 `recipe-not-editable` otherwise). Requires `If-Match` with the " +
                "recipe `etag` (missing: 428; stale: 412). Same body and language check as submit (422 " +
                "`unsupported-language` changes nothing); the whole content and every translation are replaced, the recipe " +
                "waits for approval again (with the body's `visibility`) and the rejection note is cleared. Counts toward the " +
                "daily limit (429). 404 for " +
                "another user's recipe. Returns the recipe and its new `ETag`.");

        recipes.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                DeleteUserRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new DeleteUserRecipeCommand(id, ifMatch);
                if (await ValidationFilter<DeleteUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .WithName("DeleteMyRecipe")
            .WithSummary("Delete one of my recipes")
            .WithDescription(
                "Only while `pending` or `rejected` (409 `recipe-not-editable`: an approved recipe stays). `If-Match` is " +
                "optional; when sent it must be the current `etag` (412). 404 for another user's recipe. 204 on success.");

        recipes.MapPost("/{id:guid}/retry-translation", async Task<Results<Ok<MyRecipeDto>, ValidationProblem>> (
                Guid id,
                RetryMyRecipeTranslationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new UserRecipeIdCommand(id);
                if (await ValidationFilter<UserRecipeIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .RequireRateLimiting(RateLimits.TranslationRetry)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RetryMyRecipeTranslation")
            .WithSummary("Translate one of my recipes again")
            .WithDescription(SharedRetryDescription + " 404 for another user's recipe. Returns the recipe and its new `ETag`.");

        recipes.MapPost("/{id:guid}/visibility-request", async Task<Results<Ok<MyRecipeDto>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                VisibilityRequestRequest body,
                RequestMyRecipeVisibilityHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RequestMyRecipeVisibilityCommand(id, ifMatch, body);
                if (await ValidationFilter<RequestMyRecipeVisibilityCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .RequireRateLimiting(RateLimits.Account)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("RequestMyRecipeVisibility")
            .WithSummary("Ask to make one of my approved recipes private or public")
            .WithDescription(
                "`visibility` = `private` or `public` (400 otherwise). Only for an approved recipe (`status` `public` or " +
                "`private`; 409 `recipe-not-approved` otherwise) and only for the other visibility (409 " +
                "`visibility-unchanged`); an open request is replaced. Requires `If-Match` with the recipe `etag` (428 / " +
                "412). The recipe keeps its visibility and its place in My Kitchen until an admin approves the change or " +
                "declines it with a note; meanwhile `requestedVisibility` is set and `canRequestVisibilityChange` is false. " +
                "Does not count toward the daily submission limit (rate limited instead: 429 `too-many-requests`). 404 for " +
                "another user's recipe. Returns the recipe and its new `ETag`.");

        return v1;
    }

    public static RouteGroupBuilder MapUserSubmissions(this RouteGroupBuilder v1)
    {
        var submissions = v1.MapGroup("/admin/submissions")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        submissions.MapGet(string.Empty, async Task<Results<Ok<SubmissionListResponse>, ValidationProblem>> (
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListPendingSubmissionsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var request = new SubmissionListRequest(page, pageSize);
                if (await ValidationFilter<SubmissionListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));
            })
            .WithName("ListUserSubmissions")
            .WithSummary("User recipes waiting for a decision")
            .WithDescription(
                "User recipes waiting for an admin, oldest first: `kind` = `newRecipe` (a pending recipe or edit: approve or " +
                "reject) or `visibilityChange` (the author of an approved recipe asks to switch it between private and " +
                "public: approve the change or decline it), with `visibility` (current), `requestedVisibility` (what an " +
                "approval gives), the author, the languages they can be shown in and `translationMissing` (approve is " +
                "refused until a retry succeeds). Recipes of deleted accounts are left out. Paged: `page`, `pageSize` 1–100 " +
                "(default 25); `totalCount` is the tab number (also `counts.submissions` on the review queue). Open one " +
                "with `GET /admin/recipes/{id}` (every language, plus the recipe `etag` for approve and reject).");

        submissions.MapPost("/{id:guid}/approve", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                ApproveUserRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ApproveUserRecipeCommand(id, ifMatch);
                if (await ValidationFilter<ApproveUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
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
            .WithName("ApproveUserSubmission")
            .WithSummary("Approve a user recipe")
            .WithDescription(
                "Requires `If-Match` with the recipe `etag` from `GET /admin/recipes/{id}` (missing: 428; stale: 412). A new " +
                "recipe (pending, or rejected earlier: approving clears its note) gets the visibility the author asked for " +
                "(`requestedVisibility`, which a rejection keeps; `public` only for older recipes without one), shown " +
                "with its machine translations, and is added to the author's My Kitchen. A visibility change switches the approved recipe to `requestedVisibility` (My Kitchen " +
                "untouched). A private recipe is never in search, suggestions or featured recipes. 409 `recipe-not-pending` " +
                "when there is nothing to approve; 409 `translation-missing` while a language is missing (also for " +
                "private). 404 for an unknown, deleted or non-user recipe. Audited (`user-recipes.approve`). Returns the " +
                "recipe and its new `ETag`.");

        submissions.MapPost("/{id:guid}/reject", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                RejectUserRecipeRequest body,
                RejectUserRecipeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RejectUserRecipeCommand(id, ifMatch, body);
                if (await ValidationFilter<RejectUserRecipeCommand>.CheckAsync(context, command) is { } invalid)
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
            .WithName("RejectUserSubmission")
            .WithSummary("Reject a user recipe with a note")
            .WithDescription(
                "`note` (1–1,000 characters of plain text) is shown to the author, who may then edit the recipe (it comes " +
                "back to the queue) or delete it. `requestedVisibility` is kept, so approving the rejected recipe later " +
                "still gives the visibility the author asked for. Requires `If-Match` with the recipe `etag` (428 / 412). 409 " +
                "`recipe-not-pending` when it is not pending (decline a visibility change with `.../decline-visibility`). " +
                "Audited (`user-recipes.reject`). Returns the recipe and its new `ETag`.");

        submissions.MapPost("/{id:guid}/decline-visibility", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromHeader(Name = "If-Match")] string? ifMatch,
                DeclineVisibilityChangeRequest body,
                DeclineVisibilityChangeHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new DeclineVisibilityChangeCommand(id, ifMatch, body);
                if (await ValidationFilter<DeclineVisibilityChangeCommand>.CheckAsync(context, command) is { } invalid)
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
            .WithName("DeclineUserSubmissionVisibility")
            .WithSummary("Decline an author's request to make a recipe private or public")
            .WithDescription(
                "For a queue item with `kind` = `visibilityChange`. `note` (1–1,000 characters of plain text) is shown to " +
                "the author. The recipe keeps its visibility and its place in the author's My Kitchen; the request is " +
                "cleared (the author may ask again). Requires `If-Match` with the recipe `etag` (428 / 412). 409 " +
                "`no-visibility-request` when no request is open. 404 for an unknown, deleted or non-user recipe. Audited " +
                "(`user-recipes.decline-visibility`). Returns the recipe and its new `ETag`.");

        submissions.MapPost("/{id:guid}/retry-translation", async Task<Results<Ok<AdminRecipeResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "force")] bool? force,
                RetrySubmissionTranslationHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new RetrySubmissionTranslationCommand(id, force ?? false);
                if (await ValidationFilter<RetrySubmissionTranslationCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var recipe = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.ETag = recipe.Etag;
                return TypedResults.Ok(recipe);
            })
            .RequireRateLimiting(RateLimits.TranslationRetry)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RetryUserSubmissionTranslation")
            .WithSummary("Translate a user recipe again")
            .WithDescription(SharedRetryDescription + " Admins only: `force=true` translates again even when no language " +
                "is missing (e.g. after editing the source text with `PUT /admin/recipes/{id}`): every machine " +
                "translation is regenerated from the current source text and overwritten; `source` and `reviewed` " +
                "translations are never touched. 404 for an unknown, deleted or non-user recipe. Audited " +
                "(`user-recipes.retry-translation`, with `force`). Returns the recipe and its new `ETag`.");

        return v1;
    }

    private const string SharedRetryDescription =
        "For a `pending` or `rejected` recipe whose translation is missing (409 `recipe-not-editable` / " +
        "`translation-not-missing` otherwise). Runs the language check and the translation again from the stored source " +
        "text: success stores the missing machine translations (the status does not change and no submission is counted); " +
        "422 `unsupported-language` (`detectedLanguage`) and 409 `source-language-mismatch` (written in another supported " +
        "language than stored: edit the recipe) change nothing; 503 `translation-failed` (with `Retry-After`) when the AI " +
        "gave no usable answer. Rate limited per user (`RateLimits:TranslationRetry:PermitLimit`, default 10 an hour; 429 " +
        "`too-many-requests`).";

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
