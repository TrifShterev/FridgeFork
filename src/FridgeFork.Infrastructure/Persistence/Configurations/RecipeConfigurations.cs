using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class RecipeConfiguration : IEntityTypeConfiguration<Recipe>
{
    public void Configure(EntityTypeBuilder<Recipe> builder)
    {
        builder.ToTable("Recipes");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Slug).HasMaxLength(Slug.MaxLength + 20).IsUnicode(false);
        builder.HasIndex(r => r.Slug).IsUnique();

        builder.Property(r => r.ContentSource).HasDefaultValue(ContentSource.Gotvach);
        builder.Property(r => r.ServingsSource).HasDefaultValue(ServingsSource.Source);

        // Final-weight estimate (nutrition round E): small numbers, the enum values are fixed.
        builder.Property(r => r.DishType).HasConversion<byte?>();
        builder.Property(r => r.DishTypeSource).HasConversion<byte?>();
        builder.Property(r => r.DishTypeConfidence).HasConversion<byte?>();
        builder.Property(r => r.Cuisine).HasMaxLength(40);
        builder.Property(r => r.DietStatus).HasDefaultValue(ClassificationStatus.Unclassified);
        builder.Property(r => r.ImageKey).HasMaxLength(200);
        builder.Property(r => r.ImageAttribution).HasMaxLength(50);
        builder.Property(r => r.ImageSourceUrl).HasMaxLength(400);
        builder.Property(r => r.ImageSearchStatus).HasDefaultValue(RecipeImageSearchStatus.NotSearched);

        // Photo backfill queue: recipes without a photo, by search status and age.
        builder.HasIndex(r => new { r.ImageSearchStatus, r.ImageSearchedAt })
            .HasDatabaseName("IX_Recipes_ImageSearchStatus_ImageSearchedAt")
            .HasFilter("[ImageKey] IS NULL AND [DeletedAt] IS NULL");

        builder.Property(r => r.ModerationNote).HasMaxLength(1000);
        builder.Property(r => r.SourceUrl).HasMaxLength(2048);
        builder.Property(r => r.SourceCategory).HasMaxLength(100);
        builder.Property(r => r.SourceHash).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);

        builder.Property(r => r.ExternalId).HasMaxLength(64).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasIndex(r => new { r.Origin, r.ExternalId }).IsUnique().HasFilter("[ExternalId] IS NOT NULL");

        builder.Property(r => r.RowVersion).IsRowVersion();

        // Admin list: not-deleted recipes, newest change first.
        builder.HasIndex(r => new { r.DeletedAt, r.UpdatedAt })
            .HasDatabaseName("IX_Recipes_DeletedAt_UpdatedAt")
            .IsDescending(false, true)
            .IncludeProperties(r => new { r.Origin, r.Visibility, r.Course, r.Cuisine, r.Difficulty, r.ClassificationStatus, r.Minutes });

        // Admin queue: pending visibility requests.
        builder.HasIndex(r => r.RequestedVisibility)
            .HasDatabaseName("IX_Recipes_RequestedVisibility")
            .HasFilter("[RequestedVisibility] IS NOT NULL AND [DeletedAt] IS NULL");

        builder.HasIndex(r => r.AuthorId);
        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(r => r.AuthorId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasMany(r => r.Translations)
            .WithOne()
            .HasForeignKey(t => t.RecipeId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(r => r.Ingredients)
            .WithOne()
            .HasForeignKey(i => i.RecipeId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(r => r.Steps)
            .WithOne()
            .HasForeignKey(s => s.RecipeId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecipeTranslationConfiguration : IEntityTypeConfiguration<RecipeTranslation>
{
    public void Configure(EntityTypeBuilder<RecipeTranslation> builder)
    {
        builder.ToTable("RecipeTranslations");
        builder.HasKey(t => new { t.RecipeId, t.Lang });

        builder.Property(t => t.Title).HasMaxLength(200);
        builder.Property(t => t.Description).HasMaxLength(1000);
        builder.Property(t => t.RowVersion).IsRowVersion();

        // Required index: per-language reads (catalogue load, review queue counts by status).
        builder.HasIndex(t => new { t.Lang, t.RecipeId })
            .IsUnique()
            .IncludeProperties(t => t.Status);

        builder.HasOne<ApprovalBatch>()
            .WithMany()
            .HasForeignKey(t => t.ApprovalBatchId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class RecipeIngredientConfiguration : IEntityTypeConfiguration<RecipeIngredient>
{
    public void Configure(EntityTypeBuilder<RecipeIngredient> builder)
    {
        builder.ToTable("RecipeIngredients");
        builder.HasKey(i => i.Id);

        builder.ComplexProperty(i => i.Quantity, QuantityMapping.Configure);

        builder.HasIndex(i => new { i.RecipeId, i.Position }).IsUnique();

        // Required index: which recipes use a product.
        builder.HasIndex(i => i.ProductId);
        builder.HasOne<Product>()
            .WithMany()
            .HasForeignKey(i => i.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(i => i.Translations)
            .WithOne()
            .HasForeignKey(t => t.RecipeIngredientId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecipeIngredientTranslationConfiguration : IEntityTypeConfiguration<RecipeIngredientTranslation>
{
    public void Configure(EntityTypeBuilder<RecipeIngredientTranslation> builder)
    {
        builder.ToTable("RecipeIngredientTranslations");
        builder.HasKey(t => new { t.RecipeIngredientId, t.Lang });
        builder.Property(t => t.Note).HasMaxLength(400);
    }
}

internal sealed class RecipeStepConfiguration : IEntityTypeConfiguration<RecipeStep>
{
    public void Configure(EntityTypeBuilder<RecipeStep> builder)
    {
        builder.ToTable("RecipeSteps");
        builder.HasKey(s => s.Id);
        builder.HasIndex(s => new { s.RecipeId, s.Order }).IsUnique();

        builder.HasMany(s => s.Translations)
            .WithOne()
            .HasForeignKey(t => t.RecipeStepId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecipeStepTranslationConfiguration : IEntityTypeConfiguration<RecipeStepTranslation>
{
    /// <summary>Longest step text. The importer splits longer source paragraphs at sentence ends.</summary>
    public const int MaxTextLength = 4000;

    public void Configure(EntityTypeBuilder<RecipeStepTranslation> builder)
    {
        builder.ToTable("RecipeStepTranslations");
        builder.HasKey(t => new { t.RecipeStepId, t.Lang });
        builder.Property(t => t.Text).HasMaxLength(MaxTextLength);
    }
}
