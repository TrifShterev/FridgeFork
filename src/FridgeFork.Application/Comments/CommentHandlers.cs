using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Comments;

/// <summary>
/// Use case: the comments of a recipe (<c>GET /recipes/{recipeId}/comments?page=</c>). Open to guests. The recipe must be
/// listed (the recipe page's rule, <see cref="RecipeVisibility.IsListed"/>), else 404. 20 threads per page, newest thread
/// first, replies oldest first, with the public-view rules of <see cref="CommentView"/>. CanEdit / CanDelete are for the
/// caller (false for guests).
/// </summary>
public sealed class ListCommentsHandler(ICommentReader reader, ICurrentUser caller)
{
    public async Task<CommentPageResponse> HandleAsync(CommentListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var recipe = await CommentRules.RequireListedRecipeAsync(reader, query.RecipeId, cancellationToken);
        var page = query.Page ?? 1;
        var result = await reader.GetThreadPageAsync(recipe.Id, page, CommentListQuery.PageSize, cancellationToken);
        var callerId = caller.IsAuthenticated ? caller.UserId : null;
        var threads = result.Threads
            .Select(t => CommentView.Thread(t, recipe, callerId))
            .OfType<CommentThreadDto>()
            .ToList();
        return new CommentPageResponse(
            threads,
            page,
            CommentListQuery.PageSize,
            result.TotalThreads,
            (long)page * CommentListQuery.PageSize < result.TotalThreads);
    }
}

/// <summary>
/// Use case: post a comment or a reply (<c>POST /recipes/{recipeId}/comments</c>). User level and above (401 guests). Order:
/// the recipe must be listed (404); the rate limit (<see cref="CommentsOptions"/>: 429 <c>comment-limit</c>, deleted
/// comments count); a reply target must be a comment of the same recipe that is not removed (409 <c>comment-unavailable</c>).
/// A reply joins the target's thread (<c>ThreadId = replyTo.ThreadId ?? replyTo.Id</c>). Published at once. After the
/// commit the people concerned are e-mailed (<see cref="CommentNotifier"/>, best effort). Returns the new comment.
/// </summary>
public sealed class PostCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    CommentNotifier notifier,
    ICurrentUser caller,
    CommentsOptions options,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public async Task<CommentDto> HandleAsync(PostCommentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);
        var userId = caller.RequireLevel(RoleLevel.User);
        var recipe = await CommentRules.RequireListedRecipeAsync(reader, command.RecipeId, cancellationToken);

        var now = time.GetUtcNow().UtcDateTime;
        await CommentRules.CheckRateLimitAsync(reader, userId, options, now, cancellationToken);

        CommentRecord? replyTo = null;
        if (command.Body.ReplyToId is { } replyToId)
        {
            replyTo = await reader.GetAsync(replyToId, cancellationToken);
            if (replyTo is null || replyTo.RecipeId != recipe.Id || replyTo.IsRemoved)
            {
                throw new CommentUnavailableException();
            }
        }

        var id = await store.AddAsync(
            new NewComment(recipe.Id, userId, replyTo?.RootId, replyTo?.Id, command.Body.Body.Trim(), now),
            cancellationToken);
        var created = await reader.GetAsync(id, cancellationToken)
            ?? throw new EntityNotFoundException("Comment", id.ToString());

        await CommentCounts.RefreshAsync(commentCounts, commentCountReader, recipe.Id, cancellationToken);
        await notifier.NotifyAsync(created, recipe, replyTo, cancellationToken);

        return CommentView.Comment(created, CommentRules.Related(replyTo), recipe, userId);
    }
}

/// <summary>
/// Use case: the author edits their comment (<c>PUT /me/comments/{id}</c>). User level and above. Another user's comment
/// answers 404, like an unknown id; a deleted or hidden comment 409 <c>comment-unavailable</c>. Sets the "edited" mark.
/// Last write wins (no ETag). Returns the comment.
/// </summary>
public sealed class EditMyCommentHandler(ICommentStore store, ICommentReader reader, ICurrentUser caller, TimeProvider time)
{
    public async Task<CommentDto> HandleAsync(EditCommentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);
        var userId = caller.RequireLevel(RoleLevel.User);
        await CommentRules.RequireOwnAvailableAsync(reader, command.CommentId, userId, cancellationToken);

        await store.EditByAuthorAsync(
            new CommentAuthorEdit(command.CommentId, userId, command.Body.Body.Trim(), time.GetUtcNow().UtcDateTime),
            cancellationToken);

        var updated = await reader.GetAsync(command.CommentId, cancellationToken)
            ?? throw new EntityNotFoundException("Comment", command.CommentId.ToString());
        var recipe = await reader.GetRecipeAsync(updated.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Comment", command.CommentId.ToString());
        var replyTo = updated.ReplyToId is { } replyToId ? await reader.GetAsync(replyToId, cancellationToken) : null;
        return CommentView.Comment(updated, CommentRules.Related(replyTo), recipe, userId);
    }
}

/// <summary>
/// Use case: the author deletes their comment (<c>DELETE /me/comments/{id}</c>): a soft delete. User level and above.
/// Another user's comment answers 404; an already deleted or hidden one 409 <c>comment-unavailable</c>. With replies it
/// stays as a "Comment deleted" placeholder; without, it disappears. Admins can restore it.
/// </summary>
public sealed class DeleteMyCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    ICurrentUser caller,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public async Task HandleAsync(CommentIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        var comment = await CommentRules.RequireOwnAvailableAsync(reader, command.CommentId, userId, cancellationToken);
        await store.DeleteByAuthorAsync(new CommentAuthorDelete(command.CommentId, userId, time.GetUtcNow().UtcDateTime), cancellationToken);
        await CommentCounts.RefreshAsync(commentCounts, commentCountReader, comment.RecipeId, cancellationToken);
    }
}

/// <summary>The checks the comment use cases share.</summary>
internal static class CommentRules
{
    /// <summary>The recipe when it is listed for guests; otherwise 404 (as the recipe page).</summary>
    public static async Task<CommentRecipe> RequireListedRecipeAsync(ICommentReader reader, Guid recipeId, CancellationToken cancellationToken)
    {
        var recipe = await reader.GetRecipeAsync(recipeId, cancellationToken);
        if (recipe is null || !RecipeVisibility.IsListed(recipe.Origin, recipe.Visibility, recipe.Statuses))
        {
            throw new EntityNotFoundException("Recipe", recipeId.ToString());
        }

        return recipe;
    }

    /// <summary>429 <c>comment-limit</c> when the user posted the limit within the window (removed comments count).</summary>
    public static async Task CheckRateLimitAsync(
        ICommentReader reader,
        Guid userId,
        CommentsOptions options,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var window = options.Window;
        var activity = await reader.GetAuthorActivityAsync(userId, nowUtc - window, cancellationToken);
        if (activity.Count >= options.Limit)
        {
            var retryAfter = activity.OldestAt is { } oldest ? oldest + window - nowUtc : window;
            throw new CommentLimitException(options.Limit, (int)window.TotalMinutes, retryAfter);
        }
    }

    /// <summary>The caller's own comment that is not removed: 404 when unknown or someone else's, 409 when removed.</summary>
    public static async Task<CommentRecord> RequireOwnAvailableAsync(
        ICommentReader reader,
        Guid commentId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var comment = await reader.GetAsync(commentId, cancellationToken);
        if (comment is null || comment.AuthorId != userId)
        {
            throw new EntityNotFoundException("Comment", commentId.ToString());
        }

        if (comment.IsRemoved)
        {
            throw new CommentUnavailableException();
        }

        return comment;
    }

    /// <summary>A lookup holding the answered comment (empty when none).</summary>
    public static IReadOnlyDictionary<Guid, CommentRecord> Related(CommentRecord? replyTo) =>
        replyTo is null
            ? new Dictionary<Guid, CommentRecord>()
            : new Dictionary<Guid, CommentRecord> { [replyTo.Id] = replyTo };
}
