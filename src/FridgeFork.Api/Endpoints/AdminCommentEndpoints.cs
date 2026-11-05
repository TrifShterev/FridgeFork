using FridgeFork.Api.Http;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Admin.Comments;
using FridgeFork.Application.Comments;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// Admin → Comments (<c>/admin/comments</c>): the moderation list and edit, hide, unhide, delete and restore of any
/// comment. Admins with TOTP (the <c>admin</c> policy; every handler checks again). Every change is audited
/// (<c>comments.*</c>). Responses are <c>no-store</c>. Not behind the launch switch.
/// </summary>
internal static class AdminCommentEndpoints
{
    public static RouteGroupBuilder MapAdminComments(this RouteGroupBuilder v1)
    {
        var comments = v1.MapGroup("/admin/comments")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        comments.MapGet(string.Empty, async Task<Results<Ok<AdminCommentListResponse>, ValidationProblem>> (
                [AsParameters] AdminCommentListParameters parameters,
                ListAdminCommentsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var request = parameters.ToRequest(errors);
                if (EnumParameter.Problem(context, errors, ("status", typeof(AdminCommentStatus))) is { } unknownValue)
                {
                    return unknownValue;
                }

                if (await ValidationFilter<AdminCommentListRequest>.CheckAsync(context, request) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(request, context.GetRequestLanguage(), cancellationToken));
            })
            .WithName("ListAdminComments")
            .WithSummary("All comments, for moderation")
            .WithDescription(
                "Every recipe's comments, newest first. `q` (max 100 chars) matches the text, the author's name or e-mail, " +
                "or the recipe title in any language (contains, case-insensitive). `status`: `all` (default), `visible`, " +
                "`hidden` or `deleted`. Paged: `page`, `pageSize` 1–100 (default 25). Rows carry the recipe slug and title " +
                "(request language, else its own), the author's name and e-mail, the text (also of removed comments) and " +
                "the status flags. Link to a comment with `/{lang}/recipes/{recipeSlug}#comment-{id}`.");

        comments.MapPut("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                EditCommentRequest body,
                EditAdminCommentHandler handler,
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

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("EditAdminComment")
            .WithSummary("Edit any comment")
            .WithDescription(
                "Replaces the text of any comment, whatever its state (same `body` rules as posting). The comment shows as " +
                "edited (`editedByAdmin` here). The same text again changes nothing. 404 for an unknown id. Audited " +
                "(`comments.edit`, with the previous text). 204 on success.");

        comments.MapPost("/{id:guid}/hide", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                HideCommentHandler handler,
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("HideComment")
            .WithSummary("Hide a comment")
            .WithDescription(
                "Takes the comment off the public page without deleting it (with replies it shows as a placeholder; its " +
                "text is never sent publicly). Already hidden: nothing changes. 404 for an unknown id. Audited " +
                "(`comments.hide`). 204 on success.");

        comments.MapPost("/{id:guid}/unhide", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                UnhideCommentHandler handler,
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UnhideComment")
            .WithSummary("Show a hidden comment again")
            .WithDescription(
                "Undoes a hide (a deleted comment stays deleted). Not hidden: nothing changes. 404 for an unknown id. " +
                "Audited (`comments.unhide`). 204 on success.");

        comments.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                DeleteAdminCommentHandler handler,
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeleteAdminComment")
            .WithSummary("Delete any comment")
            .WithDescription(
                "A soft delete (undo with `POST /admin/comments/{id}/restore`): with replies it shows as a \"Comment " +
                "deleted\" placeholder, without replies it disappears. Already deleted: nothing changes. 404 for an " +
                "unknown id. Audited (`comments.delete`). 204 on success.");

        comments.MapPost("/{id:guid}/restore", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                RestoreCommentHandler handler,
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RestoreComment")
            .WithSummary("Restore a deleted comment")
            .WithDescription(
                "Undoes a delete, also one by the author (a hidden comment stays hidden). Not deleted: nothing changes. 404 " +
                "for an unknown id. Audited (`comments.restore`). 204 on success.");

        return v1;
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }

    /// <summary>Query string of <c>GET /admin/comments</c>.</summary>
    internal readonly record struct AdminCommentListParameters(
        [FromQuery(Name = "q")] string? Q,
        [FromQuery(Name = "status"), EnumParameter(typeof(AdminCommentStatus))] string? Status,
        [FromQuery(Name = "page")] int? Page,
        [FromQuery(Name = "pageSize")] int? PageSize)
    {
        /// <summary>The request; an unknown <c>status</c> is recorded in <paramref name="errors"/>.</summary>
        public AdminCommentListRequest ToRequest(IDictionary<string, string[]> errors) =>
            new(Q, EnumParameter.Parse<AdminCommentStatus>(Status, "status", errors), Page, PageSize);
    }
}
