using FridgeFork.Domain.Organizations;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class RetailerConfiguration : IEntityTypeConfiguration<Retailer>
{
    public void Configure(EntityTypeBuilder<Retailer> builder)
    {
        builder.ToTable("Retailers");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Code).HasMaxLength(40).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation).IsRequired();
        builder.Property(r => r.Name).HasMaxLength(80).IsRequired();
        builder.Property(r => r.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(r => r.HomeUrl).HasMaxLength(300).IsRequired();
        builder.Property(r => r.SearchUrlTemplate).HasMaxLength(300).IsRequired();
        builder.Property(r => r.ProductUrlTemplate).HasMaxLength(300);
        builder.Property(r => r.Kind).HasConversion<int>();
        builder.Property(r => r.Visibility).HasConversion<int>();
        builder.Property(r => r.Capabilities).HasConversion<int>();

        builder.HasIndex(r => r.Code).IsUnique();
        builder.HasIndex(r => new { r.CountryCode, r.IsEnabled, r.SortOrder });
    }
}

internal sealed class RetailerAccessGrantConfiguration : IEntityTypeConfiguration<RetailerAccessGrant>
{
    public void Configure(EntityTypeBuilder<RetailerAccessGrant> builder)
    {
        builder.ToTable("RetailerAccessGrants", t => t.HasCheckConstraint(
            "CK_RetailerAccessGrants_OneTarget",
            "([UserId] IS NOT NULL AND [OrganizationId] IS NULL) OR ([UserId] IS NULL AND [OrganizationId] IS NOT NULL)"));
        builder.HasKey(g => g.Id);
        builder.Property(g => g.Note).HasMaxLength(200);

        // Three independent parents (Retailers, AspNetUsers, Organizations) with no cascade path between them
        // (AspNetUsers -> Organizations is RESTRICT), so all three can cascade.
        builder.HasOne<Retailer>().WithMany().HasForeignKey(g => g.RetailerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Organization>().WithMany().HasForeignKey(g => g.OrganizationId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(g => new { g.RetailerId, g.UserId }).IsUnique().HasFilter("[UserId] IS NOT NULL");
        builder.HasIndex(g => new { g.RetailerId, g.OrganizationId }).IsUnique().HasFilter("[OrganizationId] IS NOT NULL");
        builder.HasIndex(g => g.UserId).HasFilter("[UserId] IS NOT NULL");
        builder.HasIndex(g => g.OrganizationId).HasFilter("[OrganizationId] IS NOT NULL");
    }
}

internal sealed class UserShoppingPreferenceConfiguration : IEntityTypeConfiguration<UserShoppingPreference>
{
    public void Configure(EntityTypeBuilder<UserShoppingPreference> builder)
    {
        builder.ToTable("UserShoppingPreferences");
        builder.HasKey(p => new { p.UserId, p.CountryCode });
        builder.Property(p => p.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Retailer>().WithMany().HasForeignKey(p => p.RetailerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.RetailerId);
    }
}
