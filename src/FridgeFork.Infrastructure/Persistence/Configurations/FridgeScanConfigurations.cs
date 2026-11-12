using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Fridge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class FridgeScanConfiguration : IEntityTypeConfiguration<FridgeScan>
{
    public void Configure(EntityTypeBuilder<FridgeScan> builder)
    {
        builder.ToTable("FridgeScans");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.CreatedAt).HasColumnType("datetime2");
        builder.Property(s => s.ConfirmedAt).HasColumnType("datetime2");
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(s => s.ImageQuality).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(s => s.ImageSha256).HasColumnType("binary(32)").IsRequired();
        builder.Property(s => s.Model).HasMaxLength(100).IsUnicode(false);
        builder.Property(s => s.CostUsd).HasPrecision(12, 6);
        builder.Property(s => s.FailureCode).HasMaxLength(40).IsUnicode(false);
        builder.Property(s => s.ClientKey).HasMaxLength(64).IsUnicode(false);

        // History list, retention purge.
        builder.HasIndex(s => new { s.UserId, s.CreatedAt });
        // One scan per Idempotency-Key and user.
        builder.HasIndex(s => new { s.UserId, s.ClientKey }).IsUnique().HasFilter("[ClientKey] IS NOT NULL");
        // 24-hour same-photo lookup.
        builder.HasIndex(s => new { s.UserId, s.ImageSha256, s.CreatedAt });
        // Monthly cap and retention purge scan by date alone.
        builder.HasIndex(s => s.CreatedAt);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(s => s.Detections).WithOne().HasForeignKey(d => d.ScanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FridgeScanDetectionConfiguration : IEntityTypeConfiguration<FridgeScanDetection>
{
    public void Configure(EntityTypeBuilder<FridgeScanDetection> builder)
    {
        builder.ToTable("FridgeScanDetections");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Label).HasMaxLength(60).IsRequired();
        builder.Property(d => d.Category).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.Confidence).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.Evidence).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.MatchKind).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.Review).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.Outcome).HasConversion<string>().HasMaxLength(16).IsUnicode(false);

        // Up to three ids, comma-separated (3 x 36 + 2 = 110 characters).
        builder.Property(d => d.AlternativeProductIds)
            .HasConversion(
                ids => string.Join(',', ids),
                text => text.Length == 0
                    ? new List<Guid>()
                    : text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList(),
                new ValueComparer<List<Guid>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, g) => HashCode.Combine(h, g)),
                    v => v.ToList()))
            .HasMaxLength(120).IsUnicode(false).IsRequired();

        builder.HasIndex(d => d.ScanId);

        // No cascade: deleting a catalogue product with scan history must be a deliberate act.
        builder.HasOne<Product>().WithMany().HasForeignKey(d => d.ProductId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Product>().WithMany().HasForeignKey(d => d.FinalProductId).OnDelete(DeleteBehavior.NoAction);
    }
}
