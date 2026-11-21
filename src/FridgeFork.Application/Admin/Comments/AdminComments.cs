using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Comments;

/// <summary>The admin comment list (<c>GET /api/v1/admin/comments</c>).</summary>
/// <param name="Q">Search text (max 100 chars): body, author name or e-mail, recipe title (contains, case-insensitive).</param>
/// <param name="Status">all (default), visible, hidden or deleted.</param>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record AdminCommentListRequest(string? Q, AdminCommentStatus? Status, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxTextLength = 100;
}

/// <summary>Rules for <see cref="AdminCommentListRequest"/>.</summary>
public sealed class AdminCommentListRequestValidator : AbstractValidator<AdminCommentListRequest>
{
    public AdminCommentListRequestValidator()
    {
        RuleFor(r => r.Q).MaximumLength(AdminCommentListRequest.MaxTextLength).PlainTextLine();
        RuleFor(r => r.Status).IsInEnum().When(r => r.Status is not null);
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, AdminCommentListRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>A comment in Admin → Comments. Admin only: carries the author's e-mail and the body of removed comments.</summary>
/// <param name="Id">Comment id (link to the recipe page at <c>#comment-{id}</c>).</param>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="RecipeSlug">Recipe slug.</param>
/// <param name="RecipeTitle">Recipe title in the request language (else its source language).</param>
/// <param name="AuthorId">The author, or null (erased account).</param>
/// <param name="AuthorName">The author's display name, or null.</param>
/// <param name="AuthorEmail">The author's e-mail, or null (erased account).</param>
/// <param name="ThreadId">Null for a top-level comment, else the thread's root id.</param>
/// <param name="ReplyToId">The comment answered, or null.</param>
/// <param name="Body">The stored text (also when deleted or hidden). Plain text.</param>
/// <param name="CreatedAt">Posted (UTC).</param>
/// <param name="EditedAt">Last edited (UTC), or null.</param>
/// <param name="EditedByAdmin">The last edit was an admin's.</param>
/// <param name="IsHidden">Hidden by an admin (Unhide offered).</param>
/// <param name="HiddenAt">When hidden (UTC), or null.</param>
/// <param name="IsDeleted">Soft-deleted by the author or an admin (Restore offered).</param>
/// <param name="DeletedAt">When deleted (UTC), or null.</param>
public sealed record AdminCommentDto(
    Guid Id,
    Guid RecipeId,
    string RecipeSlug,
    string RecipeTitle,
    Guid? AuthorId,
    string? AuthorName,
    string? AuthorEmail,
    Guid? ThreadId,
    Guid? ReplyToId,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    bool EditedByAdmin,
    bool IsHidden,
    DateTimeOffset? HiddenAt,
    bool IsDeleted,
    DateTimeOffset? DeletedAt);

/// <summary>A page of the admin comment list.</summary>
/// <param name="Items">Comments, newest first.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Every matching comment.</param>
public sealed record AdminCommentListResponse(IReadOnlyList<AdminCommentDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Use case: Admin → Comments, every recipe, newest first, with search and a status filter. Admin with TOTP.</summary>
public sealed class ListAdminCommentsHandler(ICommentReader reader, ICurrentUser caller)
{
    public async Task<AdminCommentListResponse> HandleAsync(AdminCommentListRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireAdmin();
        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? AdminCommentListRequest.DefaultPageSize;
        var search = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();
        var result = await reader.ListForAdminAsync(
            new AdminCommentQuery(search, request.Status ?? AdminCommentStatus.All, language, page, pageSize),
            cancellationToken);
        return new AdminCommentListResponse(
            [.. result.Items.Select(r => new AdminCommentDto(
                r.Id,
                r.RecipeId,
                r.RecipeSlug,
                r.RecipeTitle,
                r.AuthorId,
                r.AuthorName,
                r.AuthorEmail,
                r.ThreadId,
                r.ReplyToId,
                r.Body,
                Utc.From(r.CreatedAt),
                Utc.From(r.EditedAt),
                r.EditedByAdmin,
                r.HiddenAt is not null,
                Utc.From(r.HiddenAt),
                r.DeletedAt is not null,
                Utc.From(r.DeletedAt)))],
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>
/// Use case: an admin edits any comment (<c>PUT /admin/comments/{id}</c>), whatever its state. Marks it edited by an admin.
/// Audited (<see cref="AuditActions.CommentEdit"/>, with the previous text cut to 500 characters) in the same transaction.
/// </summary>
public sealed class EditAdminCommentHandler(ICommentStore store, ICommentReader reader, ICurrentUser caller, TimeProvider time)
{
    public async Task HandleAsync(EditCommentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);
        var actor = caller.RequireAdmin();
        var comment = await AdminCommentModeration.RequireAsync(reader, command.CommentId, cancellationToken);
        var body = command.Body.Body.Trim();
        if (string.Equals(body, comment.Body, StringComparison.Ordinal))
        {
            return;
        }

        var previous = comment.Body.Length <= AdminCommentModeration.AuditTextLength
            ? comment.Body
            : comment.Body[..AdminCommentModeration.AuditTextLength];
        await store.ModerateAsync(
            new CommentModeration(
                comment.Id,
                CommentModerationAction.Edit,
                body,
                time.GetUtcNow().UtcDateTime,
                actor,
                AuditActions.CommentEdit,
                AdminRecipeWrites.Json(new { recipeId = comment.RecipeId, authorId = comment.AuthorId, previousBody = previous })),
            cancellationToken);
    }
}

/// <summary>Use case: an admin hides a comment from the public page (<c>POST /admin/comments/{id}/hide</c>). Idempotent; audited (<see cref="AuditActions.CommentHide"/>) when it changes something.</summary>
public sealed class HideCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    ICurrentUser caller,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public Task HandleAsync(CommentIdCommand command, CancellationToken cancellationToken) =>
        AdminCommentModeration.RunAsync(
            store, reader, caller, time, command, CommentModerationAction.Hide, AuditActions.CommentHide, c => c.HiddenAt is not null, cancellationToken, commentCounts, commentCountReader);
}

/// <summary>Use case: an admin shows a hidden comment again (<c>POST /admin/comments/{id}/unhide</c>). Idempotent; audited (<see cref="AuditActions.CommentUnhide"/>) when it changes something.</summary>
public sealed class UnhideCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    ICurrentUser caller,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public Task HandleAsync(CommentIdCommand command, CancellationToken cancellationToken) =>
        AdminCommentModeration.RunAsync(
            store, reader, caller, time, command, CommentModerationAction.Unhide, AuditActions.CommentUnhide, c => c.HiddenAt is null, cancellationToken, commentCounts, commentCountReader);
}

/// <summary>Use case: an admin soft-deletes a comment (<c>DELETE /admin/comments/{id}</c>). Idempotent; audited (<see cref="AuditActions.CommentDelete"/>) when it changes something.</summary>
public sealed class DeleteAdminCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    ICurrentUser caller,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public Task HandleAsync(CommentIdCommand command, CancellationToken cancellationToken) =>
        AdminCommentModeration.RunAsync(
            store, reader, caller, time, command, CommentModerationAction.Delete, AuditActions.CommentDelete, c => c.DeletedAt is not null, cancellationToken, commentCounts, commentCountReader);
}

/// <summary>Use case: an admin restores a deleted comment (<c>POST /admin/comments/{id}/restore</c>), also one the author deleted. Idempotent; audited (<see cref="AuditActions.CommentRestore"/>) when it changes something.</summary>
public sealed class RestoreCommentHandler(
    ICommentStore store,
    ICommentReader reader,
    ICurrentUser caller,
    TimeProvider time,
    RecipeCommentCountCache? commentCounts = null,
    IRecipeCommentCountReader? commentCountReader = null)
{
    public Task HandleAsync(CommentIdCommand command, CancellationToken cancellationToken) =>
        AdminCommentModeration.RunAsync(
            store, reader, caller, time, command, CommentModerationAction.Restore, AuditActions.CommentRestore, c => c.DeletedAt is null, cancellationToken, commentCounts, commentCountReader);
}

/// <summary>The flow the admin state commands share: authorize, load (404), skip a no-op, write with the audit row.</summary>
internal static class AdminCommentModeration
{
    /// <summary>The longest previous text kept in an edit's audit details.</summary>
    public const int AuditTextLength = 500;

    public static async Task<CommentRecord> RequireAsync(ICommentReader reader, Guid commentId, CancellationToken cancellationToken) =>
        await reader.GetAsync(commentId, cancellationToken) ?? throw new EntityNotFoundException("Comment", commentId.ToString());

    public static async Task RunAsync(
        ICommentStore store,
        ICommentReader reader,
        ICurrentUser caller,
        TimeProvider time,
        CommentIdCommand command,
        CommentModerationAction action,
        string auditAction,
        Func<CommentRecord, bool> alreadyDone,
        CancellationToken cancellationToken,
        RecipeCommentCountCache? commentCounts = null,
        IRecipeCommentCountReader? commentCountReader = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var comment = await RequireAsync(reader, command.CommentId, cancellationToken);
        if (alreadyDone(comment))
        {
            return;
        }

        await store.ModerateAsync(
            new CommentModeration(
                comment.Id,
                action,
                null,
                time.GetUtcNow().UtcDateTime,
                actor,
                auditAction,
                AdminRecipeWrites.Json(new { recipeId = comment.RecipeId, authorId = comment.AuthorId })),
            cancellationToken);
        await CommentCounts.RefreshAsync(commentCounts, commentCountReader, comment.RecipeId, cancellationToken);
    }
}
