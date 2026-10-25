using FridgeFork.Domain.Auth;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class WebSearchLogConfiguration : IEntityTypeConfiguration<WebSearchLog>
{
    public void Configure(EntityTypeBuilder<WebSearchLog> builder)
    {
        builder.ToTable("WebSearchLogs");
        builder.HasKey(l => l.Id);

        builder.Property(l => l.ProductSetHash).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.Property(l => l.ClientId).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.PrimitiveCollection(l => l.RecipeIds);

        // Required index: 30-day reuse lookup.
        builder.HasIndex(l => new { l.ProductSetHash, l.Lang }).IncludeProperties(l => l.CreatedAt);

        // Daily limits per caller and the monthly cap.
        builder.HasIndex(l => new { l.UserId, l.CreatedAt });
        builder.HasIndex(l => new { l.ClientId, l.CreatedAt });
        builder.HasIndex(l => l.CreatedAt);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ApprovalBatchConfiguration : IEntityTypeConfiguration<ApprovalBatch>
{
    public void Configure(EntityTypeBuilder<ApprovalBatch> builder)
    {
        builder.ToTable("ApprovalBatches");
        builder.HasKey(b => b.Id);

        builder.PrimitiveCollection(b => b.Langs)
            .ElementType(element => element.HasConversion<string>());
        builder.Property(b => b.FilterJson).HasMaxLength(4000);

        builder.HasIndex(b => b.AdminId);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.AdminId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class RecipeRevisionConfiguration : IEntityTypeConfiguration<RecipeRevision>
{
    public void Configure(EntityTypeBuilder<RecipeRevision> builder)
    {
        builder.ToTable("RecipeRevisions");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.ModerationNote).HasMaxLength(1000);

        builder.HasIndex(r => new { r.Status, r.CreatedAt });

        builder.HasOne<Recipe>().WithMany().HasForeignKey(r => r.RecipeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.AuthorId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.ToTable("Reports");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Reason).HasMaxLength(500);

        builder.HasIndex(r => new { r.Status, r.CreatedAt });

        builder.HasOne<Recipe>().WithMany().HasForeignKey(r => r.RecipeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.ReporterId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).UseIdentityColumn();

        builder.Property(a => a.Action).HasMaxLength(64).IsUnicode(false);
        builder.Property(a => a.TargetType).HasMaxLength(64).IsUnicode(false);
        builder.Property(a => a.TargetId).HasMaxLength(64);
        builder.Property(a => a.Ip).HasMaxLength(45).IsUnicode(false);
        builder.Property(a => a.DetailsJson).HasMaxLength(4000);

        // Append-only and FK-free on purpose: rows outlive the users and recipes they mention.
        builder.HasIndex(a => a.At);
        builder.HasIndex(a => new { a.ActorId, a.At });
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("RefreshTokens");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.TokenHash).HasMaxLength(128).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => t.FamilyId);
        builder.HasIndex(t => t.UserId);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
