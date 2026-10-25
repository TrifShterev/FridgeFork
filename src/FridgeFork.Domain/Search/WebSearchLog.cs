using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Search;

/// <summary>
/// One web-engine search. Reused for 30 days for the same product set and language,
/// and counted for the daily and monthly limits.
/// </summary>
public class WebSearchLog : Entity
{
    /// <summary>Hex SHA-256 of the sorted product ids (the engine defines the exact input).</summary>
    public required string ProductSetHash { get; set; }

    public Language Lang { get; set; }

    /// <summary>The recipes the search returned (or reused).</summary>
    public List<Guid> RecipeIds { get; set; } = [];

    public DateTime CreatedAt { get; set; }

    /// <summary>The signed-in caller, or null for a guest.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The guest's random client id from localStorage, or null for a signed-in caller.</summary>
    public string? ClientId { get; set; }

    /// <summary>True when the answer came from an earlier log row and no AI call was made.</summary>
    public bool CacheHit { get; set; }

    public int? PromptTokens { get; set; }

    public int? OutputTokens { get; set; }

    public int? TotalTokens { get; set; }
}
