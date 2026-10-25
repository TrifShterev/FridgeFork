using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Moderation;

/// <summary>
/// One bulk approval of translations. Every translation it approved points at it
/// (<c>RecipeTranslation.ApprovalBatchId</c>), so the whole batch can be undone.
/// </summary>
public class ApprovalBatch : Entity
{
    public Guid AdminId { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>The languages approved (EN, FI or both).</summary>
    public List<Language> Langs { get; set; } = [];

    public ApprovalScope Scope { get; set; }

    /// <summary>The review-queue filter, as JSON, when <see cref="Scope"/> is Filter.</summary>
    public string? FilterJson { get; set; }

    /// <summary>The number of translations approved (the count the admin confirmed).</summary>
    public int Count { get; set; }

    public DateTime? UndoneAt { get; set; }

    public Guid? UndoneBy { get; set; }
}

public enum ApprovalScope
{
    Selection = 0,
    Filter = 1,
    All = 2,
}
