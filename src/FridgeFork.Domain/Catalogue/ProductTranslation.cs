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

    /// <summary>What to type into a shop's search box for this product in this language. Null = none.</summary>
    public string? ShopSearchTerm { get; set; }

    /// <summary>Null when there is no term. Users only see Reviewed terms.</summary>
    public FridgeFork.Domain.Retailers.ShopHintStatus? ShopSearchTermStatus { get; set; }
}
