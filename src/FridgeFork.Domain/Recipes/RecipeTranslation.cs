using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Recipes;

/// <summary>
/// A recipe's title and description in one language, with its review state. The status also
/// covers that language's step texts and ingredient notes, which are reviewed together.
/// </summary>
public class RecipeTranslation
{
    public Guid RecipeId { get; set; }

    public Language Lang { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public TranslationStatus Status { get; set; }

    /// <summary>The admin who approved it.</summary>
    public Guid? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }

    /// <summary>The bulk approval that approved it; null when approved one by one.</summary>
    public Guid? ApprovalBatchId { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>SQL Server rowversion, exposed as the ETag for concurrent edits.</summary>
    public byte[] RowVersion { get; set; } = [];
}
