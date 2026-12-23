using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class RecipeNutritionConfiguration : IEntityTypeConfiguration<RecipeNutrition>
{
    public void Configure(EntityTypeBuilder<RecipeNutrition> builder)
    {
        builder.ToTable("RecipeNutrition");
        builder.HasKey(n => n.RecipeId);

        builder.Property(n => n.InputHash).HasMaxLength(32).IsFixedLength();
        builder.Property(n => n.EnergyKcal).HasPrecision(9, 3);
        builder.Property(n => n.ProteinG).HasPrecision(9, 3);
        builder.Property(n => n.CarbohydrateG).HasPrecision(9, 3);
        builder.Property(n => n.FatG).HasPrecision(9, 3);
        builder.Property(n => n.FibreG).HasPrecision(9, 3);
        builder.Property(n => n.SugarsG).HasPrecision(9, 3);
        builder.Property(n => n.SaltG).HasPrecision(9, 3);
        builder.Property(n => n.EstimatedFinalWeightGrams).HasPrecision(9, 3);
        builder.Property(n => n.ExcludedJson).HasMaxLength(2048);
        builder.Property(n => n.HiddenByAdmin).HasDefaultValue(false);

        builder.HasOne<Recipe>()
            .WithOne()
            .HasForeignKey<RecipeNutrition>(n => n.RecipeId)
            .OnDelete(DeleteBehavior.Cascade);

        // The recalculation worker's queue.
        builder.HasIndex(n => n.IsStale).HasFilter("[IsStale] = 1").HasDatabaseName("IX_RecipeNutrition_IsStale");
        builder.HasIndex(n => n.Status);
    }
}

internal sealed class RecipeNutritionHistoryConfiguration : IEntityTypeConfiguration<RecipeNutritionHistory>
{
    public void Configure(EntityTypeBuilder<RecipeNutritionHistory> builder)
    {
        builder.ToTable("RecipeNutritionHistory");
        builder.HasKey(h => h.Id);
        builder.Property(h => h.EnergyKcal).HasPrecision(9, 3);

        builder.HasOne<Recipe>()
            .WithMany()
            .HasForeignKey(h => h.RecipeId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(h => new { h.RecipeId, h.CalculatedAt });
    }
}
