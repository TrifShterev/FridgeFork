using FridgeFork.Api.Http;
using FridgeFork.Application.Comments;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Recipe comments: the public list and posting (<c>/recipes/{recipeId}/comments</c>, behind the launch switch like the
/// recipe page) and the author's own edits (<c>/me/comments/{id}</c>). Each endpoint binds, validates, calls one handler
/// and returns its DTO; every handler checks the caller again (the author is always the caller from the access token).
/// Comments are plain text and are not translated.
/// </summary>
internal static class CommentEndpoints
{
    public const string CommentsTag = "Comments";

    public static RouteGroupBuilder MapComments(this RouteGroupBuilder v1)
    {
        var recipeComments = v1.MapGroup("/recipes/{recipeId:guid}/comments")
            .WithTags(CommentsTag)
            .RequireLaunched()
            .ProducesProblem(StatusCodes.Status404NotFound);

        recipeComments.MapGet(string.Empty, async Task<Results<Ok<CommentPageResponse>, ValidationProblem>> (
                Guid recipeId,
                [FromQuery(Name = "page")] int? page,
                ListCommentsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new CommentListQuery(recipeId, page);
                if (await ValidationFilter<CommentListQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                var result = await handler.HandleAsync(query, cancellationToken);
                context.Response.Headers.CacheControl = "private, no-store";
                return TypedResults.Ok(result);
            })
            .WithName("ListRecipeComments")
            .WithSummary("Comments of a recipe")
            .WithDescription(
                "Open to guests (send the bearer token when signed in: `canEdit` / `canDelete` are for the caller). 404 when " +
                "the recipe does not exist or is not public (as `GET /recipes/{slug}`). 20 threads per `page` (default 1), " +
                "newest thread first; each thread is its root comment plus every reply in one flat list, oldest first, with " +
                "`replyToId` / `replyToName` for the \"replying to\" label. A deleted or hidden comment that has replies is a " +
                "placeholder (`isRemoved` = true, no `body` or `authorName`); without replies it is left out, and so is a " +
                "thread with nothing left. `isAuthorDeleted`: show \"Deleted user\". `isRecipeAuthor`: the Author badge (user " +
                "recipes). `hasMore` drives \"Show more\". Bodies are plain text, in the language they were written in. " +
                "Sent with `Cache-Control: private, no-store`.");

        recipeComments.MapPost(string.Empty, async Task<Results<Created<CommentDto>, ValidationProblem>> (
                Guid recipeId,
                PostCommentRequest body,
                PostCommentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<PostCommentRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new PostCommentCommand(recipeId, body);
                if (await ValidationFilter<PostCommentCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                var comment = await handler.HandleAsync(command, cancellationToken);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/recipes/{recipeId}/comments", comment);
            })
            .RequireAuthorization(AuthPolicies.User)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("PostRecipeComment")
            .WithSummary("Comment on a recipe, or reply")
            .WithDescription(
                "Signed-in users (401 guests). `body`: plain text, 1–2,000 characters, line breaks allowed. `replyToId` " +
                "answers a comment of the same recipe (a root or a reply; the reply joins that thread); a deleted or hidden " +
                "target, or one of another recipe, answers 409 `comment-unavailable`. Published at once. Rate limit " +
                "(`Comments:MaxPerWindow`, default 10 per `Comments:WindowMinutes`, default 10; deleted comments count): 429 " +
                "`comment-limit` with `Retry-After` and `retryAfterSeconds`, `limit`, `windowMinutes`. The author of the " +
                "answered comment and, on a user recipe, the recipe's author get an e-mail unless they turned it off " +
                "(`PUT /me/preferences`). Returns 201 with the comment.");

        var mine = v1.MapGroup("/me/comments")
            .WithTags(CommentsTag)
            .RequireAuthorization(AuthPolicies.User)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        mine.MapPut("/{id:guid}", async Task<Results<Ok<CommentDto>, ValidationProblem>> (
                Guid id,
                EditCommentRequest body,
                EditMyCommentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<EditCommentRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new EditCommentCommand(id, body);
                if (await ValidationFilter<EditCommentCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .WithName("EditMyComment")
            .WithSummary("Edit one of my comments")
            .WithDescription(
                "Only your own comment (404 for an unknown id or someone else's). 409 `comment-unavailable` when it was " +
                "deleted or hidden. Same `body` rules as posting. Sets `editedAt` (show \"edited\"). No `If-Match`: the last " +
                "write wins. Returns the comment.");

        mine.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                DeleteMyCommentHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new CommentIdCommand(id);
                if (await ValidationFilter<CommentIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteMyComment")
            .WithSummary("Delete one of my comments")
            .WithDescription(
                "Only your own comment (404 for an unknown id or someone else's); 409 `comment-unavailable` when it is " +
                "already deleted or hidden. A soft delete: with replies it stays as a \"Comment deleted\" placeholder, " +
                "without replies it disappears. 204 on success.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
