using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class NutritionSourceConfiguration : IEntityTypeConfiguration<NutritionSource>
{
    public void Configure(EntityTypeBuilder<NutritionSource> builder)
    {
        builder.ToTable("NutritionSources");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedOnAdd();
        builder.Property(s => s.Code).HasMaxLength(32).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasIndex(s => s.Code).IsUnique();
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.Licence).HasMaxLength(100);
        builder.Property(s => s.AttributionText).HasMaxLength(300);
        builder.Property(s => s.Url).HasMaxLength(300);
        builder.Property(s => s.ReleaseLabel).HasMaxLength(100);
    }
}

internal sealed class FoodNutritionConfiguration : IEntityTypeConfiguration<FoodNutrition>
{
    public void Configure(EntityTypeBuilder<FoodNutrition> builder)
    {
        builder.ToTable("FoodNutrition");
        builder.HasKey(f => f.Id);

        builder.Property(f => f.SourceFoodId).HasMaxLength(32).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasIndex(f => new { f.SourceId, f.SourceFoodId }).IsUnique();

        // Per 100 g edible portion. All nullable: null is "not analysed", never 0.
        builder.Property(f => f.EdiblePercent).HasPrecision(9, 3);
        builder.Property(f => f.EnergyKcal).HasPrecision(9, 3);
        builder.Property(f => f.SourceEnergyKcal).HasPrecision(9, 3);
        builder.Property(f => f.ProteinG).HasPrecision(9, 3);
        builder.Property(f => f.CarbohydrateG).HasPrecision(9, 3);
        builder.Property(f => f.FatG).HasPrecision(9, 3);
        builder.Property(f => f.FibreG).HasPrecision(9, 3);
        builder.Property(f => f.SugarsG).HasPrecision(9, 3);
        builder.Property(f => f.AlcoholG).HasPrecision(9, 3);
        builder.Property(f => f.SaltG).HasPrecision(9, 3);

        builder.Property(f => f.Citation).HasMaxLength(500);

        builder.HasOne(f => f.Source)
            .WithMany()
            .HasForeignKey(f => f.SourceId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(f => f.Names)
            .WithOne()
            .HasForeignKey(n => n.FoodNutritionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(f => f.Portions)
            .WithOne()
            .HasForeignKey(p => p.FoodNutritionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FoodNutritionNameConfiguration : IEntityTypeConfiguration<FoodNutritionName>
{
    public void Configure(EntityTypeBuilder<FoodNutritionName> builder)
    {
        builder.ToTable("FoodNutritionNames");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Name).HasMaxLength(200);

        // Matching: all foods named X in a language.
        builder.HasIndex(n => new { n.Lang, n.Name });
        builder.HasIndex(n => n.FoodNutritionId);
    }
}

internal sealed class FoodPortionConfiguration : IEntityTypeConfiguration<FoodPortion>
{
    public void Configure(EntityTypeBuilder<FoodPortion> builder)
    {
        builder.ToTable("FoodPortions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Description).HasMaxLength(100);
        builder.Property(p => p.Amount).HasPrecision(9, 3);
        builder.Property(p => p.GramWeight).HasPrecision(9, 3);
        builder.Property(p => p.MillilitreVolume).HasPrecision(9, 3);
        builder.HasIndex(p => p.FoodNutritionId);
    }
}
