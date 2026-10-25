using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Moderation;

/// <summary>An edit to a public user recipe. The live version stays until an admin approves it.</summary>
public class RecipeRevision : Entity
{
    public Guid RecipeId { get; set; }

    public Guid AuthorId { get; set; }

    /// <summary>The proposed recipe content as JSON (shape owned by the user-recipes feature).</summary>
    public required string ContentJson { get; set; }

    public DateTime CreatedAt { get; set; }

    public RevisionStatus Status { get; set; }

    public Guid? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }

    /// <summary>The admin's note to the author on rejection.</summary>
    public string? ModerationNote { get; set; }
}

public enum RevisionStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
}
