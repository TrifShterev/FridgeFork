using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("Products");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.ExternalId).HasMaxLength(200).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasIndex(p => p.ExternalId).IsUnique().HasFilter("[ExternalId] IS NOT NULL");

        builder.Property(p => p.DietTraits).HasConversion<int>().HasDefaultValue(ProductDietTraits.None);
        builder.Property(p => p.DietStatus).HasDefaultValue(ClassificationStatus.Unclassified);

        builder.Property(p => p.Allergens).HasConversion<long>().HasDefaultValue(Allergen.None);
        builder.Property(p => p.AllergenStatus).HasDefaultValue(ClassificationStatus.Unclassified);
        builder.Property(p => p.AllergenDraftConfidence).HasMaxLength(8);
        builder.Property(p => p.AllergenDraftReason).HasMaxLength(200);
        // AllergensReviewedBy has no FK (like ApplicationUser.CreatedBy); UserContentEraser clears it.

        builder.ComplexProperty(p => p.TypicalPack, q =>
        {
            q.Property(x => x.Amount).HasColumnName("TypicalPackAmount").HasPrecision(10, 3);
            q.Property(x => x.AmountMax).HasColumnName("TypicalPackAmountMax").HasPrecision(10, 3);
            q.Property(x => x.Unit).HasColumnName("TypicalPackUnit");
        });

        builder.HasMany(p => p.Translations)
            .WithOne()
            .HasForeignKey(t => t.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProductTranslationConfiguration : IEntityTypeConfiguration<ProductTranslation>
{
    public void Configure(EntityTypeBuilder<ProductTranslation> builder)
    {
        builder.ToTable("ProductTranslations");
        builder.HasKey(t => new { t.ProductId, t.Lang });

        builder.Property(t => t.Name).HasMaxLength(100);
        builder.Property(t => t.ShopSearchTerm).HasMaxLength(80);

        // JSON array of strings in an nvarchar(max) column.
        builder.PrimitiveCollection(t => t.Synonyms);
    }
}
