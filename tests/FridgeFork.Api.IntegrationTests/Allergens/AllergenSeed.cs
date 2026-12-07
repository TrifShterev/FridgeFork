using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Allergens;

/// <summary>Writes catalogue products with chosen allergen state straight into the database.</summary>
internal static class AllergenSeed
{
    public static async Task<Guid> AddProductAsync(
        FridgeForkDbContext db,
        string externalId,
        string? bg = null,
        string? en = null,
        string? fi = null,
        ClassificationStatus status = ClassificationStatus.Unclassified,
        Allergen allergens = Allergen.None,
        string? confidence = null,
        string? reason = null,
        DateTime? reviewedAt = null)
    {
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var translations = new List<ProductTranslation>();
        if (bg is not null)
        {
            translations.Add(new ProductTranslation { ProductId = id, Lang = Language.Bg, Name = bg, Status = TranslationStatus.Source, UpdatedAt = now });
        }

        if (en is not null)
        {
            translations.Add(new ProductTranslation { ProductId = id, Lang = Language.En, Name = en, Status = TranslationStatus.Reviewed, UpdatedAt = now });
        }

        if (fi is not null)
        {
            translations.Add(new ProductTranslation { ProductId = id, Lang = Language.Fi, Name = fi, Status = TranslationStatus.Reviewed, UpdatedAt = now });
        }

        db.Products.Add(new Product
        {
            Id = id,
            ExternalId = externalId,
            Category = ProductCategory.Vegetables,
            Status = ProductStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
            Allergens = allergens,
            AllergenStatus = status,
            AllergenDraftConfidence = confidence,
            AllergenDraftReason = reason,
            AllergensReviewedAt = reviewedAt,
            Translations = translations,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }
}
