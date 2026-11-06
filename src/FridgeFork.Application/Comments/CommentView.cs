using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Comments;

/// <summary>
/// The public-view rules of comments, in one place (pure, no I/O):
/// <list type="bullet">
/// <item>A comment that is not removed is shown in full.</item>
/// <item>A removed (deleted or hidden) comment is shown as a placeholder (no body, no author, no edit mark) only when a shown
/// comment answers it, directly or through other placeholders; the root is a placeholder when anything else of its thread
/// is shown. Otherwise it is omitted.</item>
/// <item>A thread with nothing but removed comments is omitted (<see cref="Thread"/> returns null).</item>
/// <item>The body of a removed comment never leaves the server.</item>
/// <item>CanEdit / CanDelete: the caller's own comment that is not removed (admins moderate in <c>/admin/comments</c>).</item>
/// </list>
/// </summary>
public static class CommentView
{
    /// <summary>The thread as shown to <paramref name="callerId"/> (null for guests), or null when nothing of it is shown.</summary>
    public static CommentThreadDto? Thread(CommentThreadRecord thread, CommentRecipe recipe, Guid? callerId)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(recipe);

        var all = new List<CommentRecord>(thread.Replies.Count + 1) { thread.Root };
        all.AddRange(thread.Replies);
        var byId = new Dictionary<Guid, CommentRecord>();
        foreach (var comment in all)
        {
            byId.TryAdd(comment.Id, comment);
        }

        var shown = new HashSet<Guid>(all.Where(c => !c.IsRemoved).Select(c => c.Id));
        if (shown.Count == 0)
        {
            return null;
        }

        // Keep every removed comment that a shown comment answers (transitively), so "replying to" never dangles.
        var pending = new Queue<Guid>(shown);
        while (pending.TryDequeue(out var id))
        {
            if (byId[id].ReplyToId is { } target && byId.ContainsKey(target) && shown.Add(target))
            {
                pending.Enqueue(target);
            }
        }

        shown.Add(thread.Root.Id);

        var replies = thread.Replies
            .Where(r => shown.Contains(r.Id))
            .Select(r => Comment(r, byId, recipe, callerId))
            .ToList();
        return new CommentThreadDto(
            Comment(thread.Root, byId, recipe, callerId),
            replies,
            replies.Count(r => !r.IsRemoved));
    }

    /// <summary>
    /// One comment as shown to <paramref name="callerId"/>. <paramref name="related"/> must hold the answered comment (for
    /// <see cref="CommentDto.ReplyToName"/>) when there is one; missing entries give a null name, and so does an answered
    /// comment that is removed (deleted or hidden) or whose account is erased.
    /// </summary>
    public static CommentDto Comment(
        CommentRecord comment,
        IReadOnlyDictionary<Guid, CommentRecord> related,
        CommentRecipe recipe,
        Guid? callerId)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(related);
        ArgumentNullException.ThrowIfNull(recipe);

        // A removed (deleted or hidden) answered comment is a placeholder with no author, so its name must not leak here.
        var replyToName = comment.ReplyToId is { } target
            && related.TryGetValue(target, out var answered)
            && !answered.IsRemoved
            && answered.AuthorId is not null
                ? answered.AuthorName
                : null;

        if (comment.IsRemoved)
        {
            return new CommentDto(
                comment.Id,
                comment.ThreadId,
                comment.ReplyToId,
                replyToName,
                AuthorName: null,
                IsAuthorDeleted: false,
                IsRecipeAuthor: false,
                Body: null,
                Utc.From(comment.CreatedAt),
                EditedAt: null,
                IsRemoved: true,
                CanEdit: false,
                CanDelete: false);
        }

        var own = callerId is { } caller && comment.AuthorId == caller;
        return new CommentDto(
            comment.Id,
            comment.ThreadId,
            comment.ReplyToId,
            replyToName,
            comment.AuthorId is null ? null : comment.AuthorName,
            comment.AuthorId is null,
            IsRecipeAuthor(comment, recipe),
            comment.Body,
            Utc.From(comment.CreatedAt),
            Utc.From(comment.EditedAt),
            IsRemoved: false,
            CanEdit: own,
            CanDelete: own);
    }

    /// <summary>The author wrote the (user) recipe the comment is on: the Author badge.</summary>
    public static bool IsRecipeAuthor(CommentRecord comment, CommentRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(recipe);
        return recipe.Origin == Origin.User && recipe.AuthorId is { } author && comment.AuthorId == author;
    }
}
