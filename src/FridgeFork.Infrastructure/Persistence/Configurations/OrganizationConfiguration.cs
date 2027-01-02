using FridgeFork.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("Organizations");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Name).HasMaxLength(120).IsRequired();
        builder.Property(o => o.RegistryId).HasMaxLength(32).IsRequired();
        builder.Property(o => o.NormalizedRegistryId)
            .HasMaxLength(32)
            .IsUnicode(false)
            .UseCollation(FridgeForkDbContext.BinaryCollation)
            .IsRequired();
        builder.Property(o => o.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false);
        builder.Property(o => o.VatNumber).HasMaxLength(20);

        builder.Property(o => o.Plan).HasConversion<string>().HasMaxLength(24).IsUnicode(false).HasDefaultValue(OrganizationPlan.None);

        builder.HasIndex(o => o.NormalizedRegistryId).IsUnique();
    }
}

internal sealed class ApplicationUserOrganizationConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.HasOne<Organization>().WithMany().HasForeignKey(u => u.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(u => new { u.OrganizationId, u.DeletedAt });

        // CreatedBy has no FK: a SET NULL self-reference on AspNetUsers hits SQL Server's multiple-cascade-paths error.
        builder.HasIndex(u => new { u.CreatedBy, u.DeletedAt }).HasFilter("[CreatedBy] IS NOT NULL");
        builder.ToTable(t => t.HasCheckConstraint("CK_AspNetUsers_CompanyUserLimit", "[CompanyUserLimit] IS NULL OR ([CompanyUserLimit] >= 0 AND [CompanyUserLimit] <= 10000)"));
    }
}
