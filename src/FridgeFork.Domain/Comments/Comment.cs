using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Comments;

/// <summary>
/// A comment on a recipe. Everyone reads comments; signed-in users write them. Threads are two levels deep: a
/// top-level comment (<see cref="ThreadId"/> null) and flat replies, which all point at the thread's root comment.
/// A removed comment (soft-deleted by its author or an admin, or hidden by an admin) keeps its row so its replies stay
/// attached; the body is not shown while it is removed. Text is plain text.
/// </summary>
public sealed class Comment : Entity
{
    /// <summary>Longest allowed <see cref="Body"/>, in characters.</summary>
    public const int MaxBodyLength = 2000;

    public Guid RecipeId { get; set; }

    /// <summary>The author. Null once the account is erased; such comments show as "Deleted user".</summary>
    public Guid? AuthorId { get; set; }

    /// <summary>The root comment of the thread this comment belongs to. Null for a top-level comment.</summary>
    public Guid? ThreadId { get; set; }

    /// <summary>
    /// The comment being answered, for the "replying to name" label. Null for a top-level comment; equals
    /// <see cref="ThreadId"/> when the reply answers the root.
    /// </summary>
    public Guid? ReplyToId { get; set; }

    /// <summary>Plain text, at most <see cref="MaxBodyLength"/> characters.</summary>
    public string Body { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    /// <summary>When the body was last edited (by the author or an admin); null if never.</summary>
    public DateTime? EditedAt { get; set; }

    /// <summary>True when the last edit was made by an admin rather than the author.</summary>
    public bool EditedByAdmin { get; set; }

    /// <summary>Soft delete: set when the author or an admin deleted the comment.</summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>The user (author or admin) who deleted the comment.</summary>
    public Guid? DeletedBy { get; set; }

    /// <summary>Set when an admin hid the comment (moderation). A hidden comment can be shown again.</summary>
    public DateTime? HiddenAt { get; set; }

    /// <summary>The admin who hid the comment.</summary>
    public Guid? HiddenBy { get; set; }

    /// <summary>SQL Server rowversion, the concurrency token for edits and moderation.</summary>
    public byte[] RowVersion { get; set; } = [];

    /// <summary>True for a top-level comment, false for a reply.</summary>
    public bool IsTopLevel => ThreadId is null;

    /// <summary>True when the comment is deleted or hidden, so its body is not shown.</summary>
    public bool IsRemoved => DeletedAt is not null || HiddenAt is not null;

    /// <summary>The id of the thread's root comment: this comment's own id when it is top-level.</summary>
    public Guid RootId => ThreadId ?? Id;
}
