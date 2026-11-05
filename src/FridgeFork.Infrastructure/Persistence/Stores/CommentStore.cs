using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Comments;
using FridgeFork.Domain.Comments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Writes of recipe comments. Every method is one serializable transaction on a private context
/// (<see cref="UnitOfWork"/>); a moderation change and its audit row commit together. Last write wins: the row is
/// re-read inside the transaction, so no RowVersion is compared.
/// </summary>
public sealed class CommentStore(DbContextOptions<FridgeForkDbContext> options) : ICommentStore
{
    public async Task<Guid> AddAsync(NewComment comment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(comment);

        try
        {
            return await UnitOfWork.RunAsync(
                options,
                async (tx, ct) =>
                {
                    var row = new Comment
                    {
                        RecipeId = comment.RecipeId,
                        AuthorId = comment.AuthorId,
                        ThreadId = comment.ThreadId,
                        ReplyToId = comment.ReplyToId,
                        Body = comment.Body,
                        CreatedAt = comment.CreatedAt,
                        EditedByAdmin = false,
                    };
                    tx.Comments.Add(row);
                    await tx.SaveChangesAsync(ct);
                    return row.Id;
                },
                cancellationToken);
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) == SqlErrors.ForeignKeyViolation)
        {
            // The recipe, the reply target or the thread root vanished between the handler's checks and the insert.
            throw new EntityNotFoundException("Comment", (comment.ReplyToId ?? comment.RecipeId).ToString());
        }
    }

    public Task EditByAuthorAsync(CommentAuthorEdit command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var row = await LoadOwnActiveAsync(tx, command.CommentId, command.AuthorId, ct);
                row.Body = command.Body;
                row.EditedAt = command.At;
                row.EditedByAdmin = false;
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public Task DeleteByAuthorAsync(CommentAuthorDelete command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var row = await LoadOwnActiveAsync(tx, command.CommentId, command.AuthorId, ct);
                row.DeletedAt = command.At;
                row.DeletedBy = command.AuthorId;
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public Task ModerateAsync(CommentModeration command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Action == CommentModerationAction.Edit && command.Body is null)
        {
            throw new ArgumentException("An edit needs a body.", nameof(command));
        }

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var row = await tx.Comments.FirstOrDefaultAsync(c => c.Id == command.CommentId, ct)
                    ?? throw new EntityNotFoundException("Comment", command.CommentId.ToString());

                switch (command.Action)
                {
                    case CommentModerationAction.Edit:
                        row.Body = command.Body!;
                        row.EditedAt = command.At;
                        row.EditedByAdmin = true;
                        break;
                    case CommentModerationAction.Hide:
                        row.HiddenAt = command.At;
                        row.HiddenBy = command.Actor.ActorId;
                        break;
                    case CommentModerationAction.Unhide:
                        row.HiddenAt = null;
                        row.HiddenBy = null;
                        break;
                    case CommentModerationAction.Delete:
                        row.DeletedAt = command.At;
                        row.DeletedBy = command.Actor.ActorId;
                        break;
                    case CommentModerationAction.Restore:
                        row.DeletedAt = null;
                        row.DeletedBy = null;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(command), command.Action, "Unknown moderation action.");
                }

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, command.AuditAction, "Comment", row.Id.ToString(), command.At, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public Task SetCommentEmailsAsync(Guid userId, bool enabled, CancellationToken cancellationToken) =>
        UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var changed = await tx.Users
                    .Where(u => u.Id == userId)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.CommentEmails, enabled), ct);
                if (changed == 0)
                {
                    throw new EntityNotFoundException("User", userId.ToString());
                }

                return true;
            },
            cancellationToken);

    /// <summary>
    /// The author's own comment, tracked. A foreign or unknown id is not found (ids of other users' comments are not
    /// revealed); a removed comment (deleted or hidden) is <see cref="CommentUnavailableException"/>.
    /// </summary>
    private static async Task<Comment> LoadOwnActiveAsync(FridgeForkDbContext tx, Guid commentId, Guid authorId, CancellationToken ct)
    {
        var row = await tx.Comments.FirstOrDefaultAsync(c => c.Id == commentId && c.AuthorId == authorId, ct)
            ?? throw new EntityNotFoundException("Comment", commentId.ToString());
        if (row.IsRemoved)
        {
            throw new CommentUnavailableException();
        }

        return row;
    }
}
