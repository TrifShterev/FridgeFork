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

    /// <summary>EU Annex II allergens of the generic product. Meaningful only when <see cref="AllergenStatus"/> is Confirmed.</summary>
    public Allergen Allergens { get; set; } = Allergen.None;

    /// <summary>Where <see cref="Allergens"/> came from. Only Confirmed values may reach users.</summary>
    public ClassificationStatus AllergenStatus { get; set; } = ClassificationStatus.Unclassified;

    public DateTime? AllergensReviewedAt { get; set; }

    /// <summary>Reviewing admin. No FK; cleared when that account is erased.</summary>
    public Guid? AllergensReviewedBy { get; set; }

    /// <summary>Records AI-suggested allergens. Never overwrites confirmed ones; returns whether applied.</summary>
    public bool SuggestAllergens(Allergen allergens) => SuggestAllergens(allergens, null, null);

    /// <summary>Records AI-suggested allergens with the model's confidence ("high"/"low") and a short reason for the reviewer.</summary>
    public bool SuggestAllergens(Allergen allergens, string? confidence, string? reason)
    {
        if (AllergenStatus == ClassificationStatus.Confirmed)
        {
            return false;
        }

        Allergens = AllergenRules.Normalize(allergens);
        AllergenStatus = ClassificationStatus.Suggested;
        AllergenDraftConfidence = confidence;
        AllergenDraftReason = reason;
        return true;
    }

    /// <summary>The AI's confidence in its draft ("high"/"low"). Kept after confirmation so the reviewer can still see what the AI said.</summary>
    public string? AllergenDraftConfidence { get; set; }

    /// <summary>The AI's short reason for its draft (plain text, at most 200 characters). Kept after confirmation.</summary>
    public string? AllergenDraftReason { get; set; }

    /// <summary>Records reviewer-confirmed allergens. <paramref name="reviewedBy"/> is null for imported reviewed data.</summary>
    public void ConfirmAllergens(Allergen allergens, Guid? reviewedBy, DateTime reviewedAt)
    {
        var normalized = AllergenRules.Normalize(allergens);
        if (!AllergenRules.IsValid(normalized))
        {
            throw new ArgumentException("Invalid allergen combination.", nameof(allergens));
        }

        Allergens = normalized;
        AllergenStatus = ClassificationStatus.Confirmed;
        AllergensReviewedBy = reviewedBy;
        AllergensReviewedAt = reviewedAt;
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
