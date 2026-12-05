using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Domain.Catalogue;

/// <summary>
/// A shared catalogue product (an ingredient you can have in the fridge). Recipes reference
/// products by id, so matching compares ids, not text. Names live in <see cref="Translations"/>.
/// </summary>
public class Product : Entity
{
    public ProductCategory Category { get; set; } = ProductCategory.Unclassified;

    /// <summary>Salt, oil and the like: counted as available even when not in the fridge.</summary>
    public bool IsPantryStaple { get; set; }

    /// <summary>Diet-relevant traits (meat, gluten, ...). Meaningful only when <see cref="DietStatus"/> is not Unclassified.</summary>
    public ProductDietTraits DietTraits { get; set; } = ProductDietTraits.None;

    /// <summary>Where <see cref="DietTraits"/> came from.</summary>
    public ClassificationStatus DietStatus { get; set; } = ClassificationStatus.Unclassified;

    /// <summary>Records AI-suggested traits. Never overwrites traits an admin confirmed; returns whether applied.</summary>
    public bool SuggestDietTraits(ProductDietTraits traits)
    {
        if (DietStatus == ClassificationStatus.Confirmed)
        {
            return false;
        }

        DietTraits = traits;
        DietStatus = ClassificationStatus.Suggested;
        return true;
    }

    /// <summary>Records admin-confirmed traits.</summary>
    public void ConfirmDietTraits(ProductDietTraits traits)
    {
        DietTraits = traits;
        DietStatus = ClassificationStatus.Confirmed;
    }

    /// <summary>Products added by the web engine or suggested by users wait for review.</summary>
    public ProductStatus Status { get; set; } = ProductStatus.Active;

    /// <summary>
    /// Import key for idempotent re-runs: the normalised Bulgarian name the importer derived
    /// (several source ingredient rows can merge into one product). Null for products not imported.
    /// </summary>
    public string? ExternalId { get; set; }

    /// <summary>Typical retail pack size, used to turn a needed amount into packs. Null = unknown.</summary>
    public Quantity? TypicalPack { get; set; }

    /// <summary>Null when there is no pack. Users only see Reviewed values.</summary>
    public FridgeFork.Domain.Retailers.ShopHintStatus? TypicalPackStatus { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<ProductTranslation> Translations { get; set; } = [];
}
