using FridgeFork.Domain.Common;

namespace FridgeFork.Domain.Catalogue;

/// <summary>A product's name in one language, with the synonyms product search also matches.</summary>
public class ProductTranslation
{
    public Guid ProductId { get; set; }

    public Language Lang { get; set; }

    public required string Name { get; set; }

    /// <summary>Other spellings and forms ("яйце", "яйца"). Matched like the name.</summary>
    public List<string> Synonyms { get; set; } = [];

    /// <summary>BG is Source. EN/FI drafts are reviewed together with the recipes that introduce them.</summary>
    public TranslationStatus Status { get; set; }

    public DateTime UpdatedAt { get; set; }
}
