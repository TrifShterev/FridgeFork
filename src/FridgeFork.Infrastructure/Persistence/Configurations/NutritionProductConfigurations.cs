using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class ProductNutritionProfileConfiguration : IEntityTypeConfiguration<ProductNutritionProfile>
{
    public void Configure(EntityTypeBuilder<ProductNutritionProfile> builder)
    {
        builder.ToTable("ProductNutritionProfiles");
        builder.HasKey(p => p.ProductId);

        builder.Property(p => p.AiConfidence).HasMaxLength(8);
        builder.Property(p => p.AiReason).HasMaxLength(200);
        builder.Property(p => p.DensityGPerMl).HasPrecision(9, 4);
        builder.Property(p => p.DefaultAmountGrams).HasPrecision(9, 2);
        builder.Property(p => p.PortionGramsPerServing).HasPrecision(9, 3);
        builder.Property(p => p.YieldGroup).HasConversion<byte?>();
        builder.Property(p => p.YieldGroupSource).HasConversion<byte?>();
        builder.Property(p => p.YieldGroupConfidence).HasConversion<byte?>();
        builder.Property(p => p.RowVersion).IsRowVersion();
        // ReviewedBy has no FK (like Product.AllergensReviewedBy); UserContentEraser clears it.

        builder.HasOne<Product>()
            .WithOne()
            .HasForeignKey<ProductNutritionProfile>(p => p.ProductId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(p => p.Food)
            .WithMany()
            .HasForeignKey(p => p.FoodNutritionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => p.FoodNutritionId).HasFilter("[FoodNutritionId] IS NOT NULL");
        builder.HasIndex(p => p.MatchStatus);
    }
}

internal sealed class ProductUnitWeightConfiguration : IEntityTypeConfiguration<ProductUnitWeight>
{
    public void Configure(EntityTypeBuilder<ProductUnitWeight> builder)
    {
        builder.ToTable("ProductUnitWeights");
        builder.HasKey(w => new { w.ProductId, w.Unit });
        builder.Property(w => w.GramsPerUnit).HasPrecision(9, 3);

        builder.HasOne<Product>()
            .WithMany()
            .HasForeignKey(w => w.ProductId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<FoodPortion>()
            .WithMany()
            .HasForeignKey(w => w.FoodPortionId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(w => w.FoodPortionId).HasFilter("[FoodPortionId] IS NOT NULL");
    }
}
