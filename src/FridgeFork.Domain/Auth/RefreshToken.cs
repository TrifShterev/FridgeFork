using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Auth;

/// <summary>
/// A rotating refresh token. Only its hash is stored. Every rotation stays in the same
/// <see cref="FamilyId"/>; reusing a replaced token revokes the whole family, except within a short grace window
/// after its replacement while no newer token was used.
/// </summary>
public class RefreshToken : Entity
{
    public Guid UserId { get; set; }

    public Guid FamilyId { get; set; }

    /// <summary>Hash of the token value (e.g. hex SHA-256). Unique.</summary>
    public required string TokenHash { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// When this token itself was rotated (the grace window starts here). Null on a replaced token: another token of the
    /// family was used first.
    /// </summary>
    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>The token that replaced this one on rotation, or won over it (an unused sibling from a grace use).</summary>
    public Guid? ReplacedById { get; set; }

    public bool IsActive(DateTime utcNow) => RevokedAt is null && ReplacedById is null && ExpiresAt > utcNow;
}
