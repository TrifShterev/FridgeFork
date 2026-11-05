using FluentValidation;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Comments;

namespace FridgeFork.Application.Comments;

/// <summary>
/// The <c>Comments</c> configuration section (the posting rate limit). Registered as a singleton by the API (bound from
/// configuration), with these defaults when the section is missing.
/// </summary>
public sealed record CommentsOptions
{
    public const string SectionName = "Comments";

    /// <summary>The default number of comments a user may post in one window.</summary>
    public const int DefaultMaxPerWindow = 10;

    /// <summary>The default window length, in minutes.</summary>
    public const int DefaultWindowMinutes = 10;

    /// <summary>
    /// Comments (top-level and replies; deleted ones still count) a user may post in any <see cref="WindowMinutes"/>
    /// (<c>Comments:MaxPerWindow</c>, default 10). Negative values count as 0.
    /// </summary>
    public int MaxPerWindow { get; init; } = DefaultMaxPerWindow;

    /// <summary>The rolling window of the limit, in minutes (<c>Comments:WindowMinutes</c>, default 10; at least 1).</summary>
    public int WindowMinutes { get; init; } = DefaultWindowMinutes;

    /// <summary>The window as a time span (at least one minute).</summary>
    public TimeSpan Window => TimeSpan.FromMinutes(Math.Max(1, WindowMinutes));

    /// <summary>The limit, never negative.</summary>
    public int Limit => Math.Max(0, MaxPerWindow);
}

/// <summary>Stable <c>code</c> values of the comment problems.</summary>
public static class CommentProblemCodes
{
    /// <summary>429: the posting rate limit is reached (see <see cref="CommentLimitException"/>).</summary>
    public const string CommentLimit = "comment-limit";

    /// <summary>409: the comment to answer, edit or delete is deleted or hidden, or belongs to another recipe.</summary>
    public const string CommentUnavailable = "comment-unavailable";
}

/// <summary>
/// The user posted <see cref="CommentsOptions.MaxPerWindow"/> comments within the window. Maps to <b>429</b>
/// <c>comment-limit</c> with <c>Retry-After</c> (seconds until the oldest counted comment leaves the window) and the
/// <c>limit</c> and <c>windowMinutes</c> extensions. Nothing was stored.
/// </summary>
public sealed class CommentLimitException : Exception
{
    public CommentLimitException(int limit, int windowMinutes, TimeSpan retryAfter)
        : base($"The limit of {limit} comments in {windowMinutes} minutes is reached.")
    {
        Limit = limit;
        WindowMinutes = windowMinutes;
        RetryAfter = retryAfter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : retryAfter;
    }

    public CommentLimitException()
        : base("The comment limit is reached.")
    {
    }

    public CommentLimitException(string message)
        : base(message)
    {
    }

    public CommentLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int Limit { get; }

    public int WindowMinutes { get; }

    /// <summary>How long until a new comment is accepted (at least one second).</summary>
    public TimeSpan RetryAfter { get; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// The comment to answer, edit or delete is no longer available: deleted or hidden (or, for a reply target, a comment of
/// another recipe). Maps to <b>409</b> <c>comment-unavailable</c> (also as the <c>code</c> extension). Nothing was stored.
/// </summary>
public sealed class CommentUnavailableException : Exception
{
    public CommentUnavailableException()
        : base("The comment is no longer available.")
    {
    }

    public CommentUnavailableException(string message)
        : base(message)
    {
    }

    public CommentUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The comment body rules shared by posting, editing and admin editing.</summary>
public static class CommentBodyRules
{
    /// <summary>Not empty or blank, at most <see cref="Comment.MaxBodyLength"/> characters, plain text (line breaks allowed).</summary>
    public static IRuleBuilderOptions<T, string?> CommentBody<T>(this IRuleBuilder<T, string?> rule) =>
        rule.NotEmpty().MaximumLength(Comment.MaxBodyLength).PlainTextBlock();
}

/// <summary>The public comment list of a recipe (<c>GET /recipes/{recipeId}/comments?page=</c>).</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="Page">1-based page of threads (default 1).</param>
public sealed record CommentListQuery(Guid RecipeId, int? Page)
{
    /// <summary>Threads per page.</summary>
    public const int PageSize = 20;

    /// <summary>The highest page number accepted.</summary>
    public const int MaxPage = 10_000;
}

/// <summary>Rules for <see cref="CommentListQuery"/>.</summary>
public sealed class CommentListQueryValidator : AbstractValidator<CommentListQuery>
{
    public CommentListQueryValidator()
    {
        RuleFor(q => q.RecipeId).NotEmpty();
        RuleFor(q => q.Page).InclusiveBetween(1, CommentListQuery.MaxPage).When(q => q.Page is not null);
    }
}

/// <summary>A new comment or reply (<c>POST /recipes/{recipeId}/comments</c>).</summary>
/// <param name="Body">Plain text, 1–2,000 characters (line breaks allowed). Not translated: shown as written.</param>
/// <param name="ReplyToId">The comment being answered (a top-level comment or a reply of the same recipe), or null for a new thread.</param>
public sealed record PostCommentRequest(string Body, Guid? ReplyToId);

/// <summary>Rules for <see cref="PostCommentRequest"/>.</summary>
public sealed class PostCommentRequestValidator : AbstractValidator<PostCommentRequest>
{
    public PostCommentRequestValidator()
    {
        RuleFor(r => r.Body).CommentBody();
        RuleFor(r => r.ReplyToId).NotEqual(Guid.Empty).When(r => r.ReplyToId is not null);
    }
}

/// <summary>A post: the recipe from the route and the body.</summary>
public sealed record PostCommentCommand(Guid RecipeId, PostCommentRequest Body);

/// <summary>Rules for <see cref="PostCommentCommand"/> (the body has its own validator).</summary>
public sealed class PostCommentCommandValidator : AbstractValidator<PostCommentCommand>
{
    public PostCommentCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>A new body for a comment (the author's edit and the admin's edit).</summary>
/// <param name="Body">Plain text, 1–2,000 characters (line breaks allowed).</param>
public sealed record EditCommentRequest(string Body);

/// <summary>Rules for <see cref="EditCommentRequest"/>.</summary>
public sealed class EditCommentRequestValidator : AbstractValidator<EditCommentRequest>
{
    public EditCommentRequestValidator()
    {
        RuleFor(r => r.Body).CommentBody();
    }
}

/// <summary>An edit: the comment from the route and the new body.</summary>
public sealed record EditCommentCommand(Guid CommentId, EditCommentRequest Body);

/// <summary>Rules for <see cref="EditCommentCommand"/> (the body has its own validator).</summary>
public sealed class EditCommentCommandValidator : AbstractValidator<EditCommentCommand>
{
    public EditCommentCommandValidator()
    {
        RuleFor(c => c.CommentId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>A command on one comment (delete, hide, unhide, restore).</summary>
public sealed record CommentIdCommand(Guid CommentId);

/// <summary>Rules for <see cref="CommentIdCommand"/>.</summary>
public sealed class CommentIdCommandValidator : AbstractValidator<CommentIdCommand>
{
    public CommentIdCommandValidator()
    {
        RuleFor(c => c.CommentId).NotEmpty();
    }
}

/// <summary>
/// A comment as the public recipe page shows it. Bodies are plain text (render with <c>white-space: pre-wrap</c>, never as
/// HTML). A removed comment (deleted or hidden) appears only as a placeholder that keeps its replies in place:
/// <c>isRemoved</c> = true and <c>body</c>, <c>authorName</c> and <c>editedAt</c> null.
/// </summary>
/// <param name="Id">Comment id (anchor <c>#comment-{id}</c>).</param>
/// <param name="ThreadId">Null for a thread's root, else the root's id.</param>
/// <param name="ReplyToId">The comment answered, or null for a root.</param>
/// <param name="ReplyToName">
/// The display name of the answered comment's author, for "replying to name"; null for a root, when the answered comment
/// is removed (deleted or hidden), or when that account was erased or has no display name (show a generic "replying to a
/// comment").
/// </param>
/// <param name="AuthorName">The author's display name; null when removed, erased (<c>isAuthorDeleted</c>) or without a display name.</param>
/// <param name="IsAuthorDeleted">The author's account was erased: show "Deleted user".</param>
/// <param name="IsRecipeAuthor">The author wrote this (user) recipe: show the Author badge.</param>
/// <param name="Body">The text, or null when removed.</param>
/// <param name="CreatedAt">Posted (UTC).</param>
/// <param name="EditedAt">Last edited (UTC), or null: show "edited" when set.</param>
/// <param name="IsRemoved">Deleted or hidden: show the "Comment deleted" placeholder.</param>
/// <param name="CanEdit">The caller may edit it (<c>PUT /me/comments/{id}</c>): their own comment, not removed.</param>
/// <param name="CanDelete">The caller may delete it (<c>DELETE /me/comments/{id}</c>): their own comment, not removed.</param>
public sealed record CommentDto(
    Guid Id,
    Guid? ThreadId,
    Guid? ReplyToId,
    string? ReplyToName,
    string? AuthorName,
    bool IsAuthorDeleted,
    bool IsRecipeAuthor,
    string? Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    bool IsRemoved,
    bool CanEdit,
    bool CanDelete);

/// <summary>A thread: a top-level comment and its replies in one flat list, oldest first.</summary>
/// <param name="Root">The top-level comment (possibly a placeholder).</param>
/// <param name="Replies">Every reply that is shown (placeholders included), oldest first.</param>
/// <param name="ReplyCount">The shown replies that are not placeholders.</param>
public sealed record CommentThreadDto(CommentDto Root, IReadOnlyList<CommentDto> Replies, int ReplyCount);

/// <summary>A page of a recipe's comment threads, newest thread first.</summary>
/// <param name="Threads">The threads of this page.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Threads per page (20).</param>
/// <param name="TotalThreads">Every shown thread of the recipe.</param>
/// <param name="HasMore">A next page exists ("Show more").</param>
public sealed record CommentPageResponse(
    IReadOnlyList<CommentThreadDto> Threads,
    int Page,
    int PageSize,
    int TotalThreads,
    bool HasMore);
