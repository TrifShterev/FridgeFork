using FridgeFork.Domain.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class AiModelConfiguration : IEntityTypeConfiguration<AiModel>
{
    public void Configure(EntityTypeBuilder<AiModel> builder)
    {
        builder.ToTable("AiModels");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Provider).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.Property(m => m.Slug).HasMaxLength(140).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation).IsRequired();
        builder.Property(m => m.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(m => m.Source).HasConversion<int>();
        builder.Property(m => m.InputModalitiesJson).HasMaxLength(400).IsRequired();
        builder.Property(m => m.SupportedParametersJson).HasMaxLength(2000).IsRequired();
        builder.Property(m => m.PromptPricePerMillionUsd).HasPrecision(18, 6);
        builder.Property(m => m.CompletionPricePerMillionUsd).HasPrecision(18, 6);
        builder.Property(m => m.ImagePriceUsd).HasPrecision(18, 6);
        builder.Property(m => m.RequestPriceUsd).HasPrecision(18, 6);
        builder.Property(m => m.RowVersion).IsRowVersion();
        builder.HasIndex(m => m.Slug).IsUnique();
    }
}

internal sealed class AiFeatureRouteConfiguration : IEntityTypeConfiguration<AiFeatureRoute>
{
    public void Configure(EntityTypeBuilder<AiFeatureRoute> builder)
    {
        builder.ToTable("AiFeatureRoutes", t =>
        {
            t.HasCheckConstraint("CK_AiFeatureRoutes_FeatureKey", "LEN([FeatureKey]) > 0");
            t.HasCheckConstraint("CK_AiFeatureRoutes_PrimaryNotFallback", "[FallbackModelId] IS NULL OR [FallbackModelId] <> [PrimaryModelId]");
        });
        builder.HasKey(r => r.Id);
        builder.Property(r => r.FeatureKey).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation).IsRequired();
        builder.Property(r => r.Mode).HasConversion<int>();
        builder.Property(r => r.RowVersion).IsRowVersion();
        builder.HasOne<AiModel>().WithMany().HasForeignKey(r => r.PrimaryModelId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AiModel>().WithMany().HasForeignKey(r => r.FallbackModelId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.FeatureKey).IsUnique();
        builder.HasIndex(r => r.PrimaryModelId);
        builder.HasIndex(r => r.FallbackModelId);
    }
}

internal sealed class AiSettingsConfiguration : IEntityTypeConfiguration<AiSettings>
{
    public void Configure(EntityTypeBuilder<AiSettings> builder)
    {
        builder.ToTable("AiSettings", t => t.HasCheckConstraint("CK_AiSettings_Singleton", "[Id] = 1"));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.RowVersion).IsRowVersion();
    }
}

internal sealed class AiCallLogConfiguration : IEntityTypeConfiguration<AiCallLog>
{
    public void Configure(EntityTypeBuilder<AiCallLog> builder)
    {
        builder.ToTable("AiCallLogs");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.FeatureKey).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(l => l.Mode).HasConversion<int>();
        builder.Property(l => l.Tier).HasConversion<int>();
        builder.Property(l => l.Outcome).HasConversion<int>();
        builder.Property(l => l.Source).HasConversion<int>();
        builder.Property(l => l.RequestedModel).HasMaxLength(140).IsUnicode(false).IsRequired();
        builder.Property(l => l.ServedModel).HasMaxLength(140).IsUnicode(false);
        builder.Property(l => l.BatchId).HasMaxLength(100).IsUnicode(false);
        builder.Property(l => l.CostUsd).HasPrecision(14, 6);
        builder.Property(l => l.ItemCount).HasDefaultValue(1);
        builder.HasIndex(l => l.CreatedAt);
        builder.HasIndex(l => new { l.FeatureKey, l.CreatedAt });
        builder.HasIndex(l => new { l.RequestedModel, l.CreatedAt });
    }
}

internal sealed class AiModelTestRunConfiguration : IEntityTypeConfiguration<AiModelTestRun>
{
    public void Configure(EntityTypeBuilder<AiModelTestRun> builder)
    {
        builder.ToTable("AiModelTestRuns");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.FeatureKey).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(t => t.ErrorCode).HasMaxLength(64).IsUnicode(false);
        builder.Property(t => t.ErrorDetail).HasMaxLength(500);
        builder.Property(t => t.CostUsd).HasPrecision(14, 6);
        builder.HasOne<AiModel>().WithMany().HasForeignKey(t => t.ModelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => new { t.ModelId, t.FeatureKey, t.CreatedAt });
    }
}
