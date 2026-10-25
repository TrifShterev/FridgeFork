using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Moderation;

/// <summary>"Report this recipe", sent by a signed-in user from any public recipe.</summary>
public class Report : Entity
{
    public Guid RecipeId { get; set; }

    public Guid ReporterId { get; set; }

    public required string Reason { get; set; }

    public DateTime CreatedAt { get; set; }

    public ReportStatus Status { get; set; }

    public Guid? ResolvedBy { get; set; }

    public DateTime? ResolvedAt { get; set; }
}

public enum ReportStatus
{
    Open = 0,
    Resolved = 1,
    Dismissed = 2,
}
