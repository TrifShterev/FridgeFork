using FridgeFork.Domain.Features;
using FridgeFork.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class FeatureSwitchConfiguration : IEntityTypeConfiguration<FeatureSwitch>
{
    public void Configure(EntityTypeBuilder<FeatureSwitch> builder)
    {
        builder.ToTable("FeatureSwitches");
        builder.HasKey(f => f.Key);
        builder.Property(f => f.Key).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
    }
}

internal sealed class OrganizationFeatureOverrideConfiguration : IEntityTypeConfiguration<OrganizationFeatureOverride>
{
    public void Configure(EntityTypeBuilder<OrganizationFeatureOverride> builder)
    {
        builder.ToTable("OrganizationFeatureOverrides");
        builder.HasKey(o => new { o.OrganizationId, o.FeatureKey });
        builder.Property(o => o.FeatureKey).HasMaxLength(64).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
        builder.HasOne<Organization>().WithMany().HasForeignKey(o => o.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(o => o.FeatureKey);
    }
}
