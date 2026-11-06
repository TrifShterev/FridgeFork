using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Users;

/// <summary>
/// One accepted agreement. Append-only: a row is never updated. When a document changes, the user accepts it again
/// and a new row is added. The rows are removed only when the user is deleted.
/// </summary>
public class UserConsent : Entity
{
    public Guid UserId { get; set; }

    public ConsentKind Kind { get; set; }

    /// <summary>The version of the document that was accepted (for example <c>2026-11-06</c>).</summary>
    public string DocumentVersion { get; set; } = string.Empty;

    /// <summary>When the user accepted it (UTC).</summary>
    public DateTime AcceptedAt { get; set; }
}
