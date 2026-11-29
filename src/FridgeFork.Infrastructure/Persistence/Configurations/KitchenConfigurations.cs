using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class KitchenMenuConfiguration : IEntityTypeConfiguration<KitchenMenu>
{
    public void Configure(EntityTypeBuilder<KitchenMenu> builder)
    {
        builder.ToTable("KitchenMenus");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Name).HasMaxLength(80).IsRequired();
        builder.Property(m => m.CreatedAt).HasColumnType("datetime2");
        builder.Property(m => m.UpdatedAt).HasColumnType("datetime2");
        builder.Property(m => m.HiddenAt).HasColumnType("datetime2");
        builder.Property(m => m.HiddenFromPlan).HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(m => new { m.UserId, m.HiddenAt });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(m => m.Items).WithOne().HasForeignKey(i => i.KitchenMenuId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class KitchenMenuItemConfiguration : IEntityTypeConfiguration<KitchenMenuItem>
{
    public void Configure(EntityTypeBuilder<KitchenMenuItem> builder)
    {
        builder.ToTable("KitchenMenuItems");
        builder.HasKey(i => new { i.KitchenMenuId, i.Position });
        builder.Property(i => i.Position).ValueGeneratedNever();
        builder.Property(i => i.Course).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(i => i.RecipeId);

        // NO ACTION, as on SavedMenus: a recipe delete must remove its menu items first.
        builder.HasOne<Recipe>().WithMany().HasForeignKey(i => i.RecipeId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class CookbookConfiguration : IEntityTypeConfiguration<Cookbook>
{
    public void Configure(EntityTypeBuilder<Cookbook> builder)
    {
        builder.ToTable("Cookbooks");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).HasMaxLength(80).IsRequired();
        builder.Property(c => c.Description).HasMaxLength(300);
        builder.Property(c => c.CreatedAt).HasColumnType("datetime2");
        builder.Property(c => c.UpdatedAt).HasColumnType("datetime2");
        builder.Property(c => c.HiddenAt).HasColumnType("datetime2");
        builder.Property(c => c.HiddenFromPlan).HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(c => new { c.UserId, c.HiddenAt });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(c => c.Entries).WithOne().HasForeignKey(e => e.CookbookId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CookbookEntryConfiguration : IEntityTypeConfiguration<CookbookEntry>
{
    public void Configure(EntityTypeBuilder<CookbookEntry> builder)
    {
        builder.ToTable("CookbookEntries", t => t.HasCheckConstraint("CK_CookbookEntries_OneTarget", KitchenTargets.CheckSql));
        builder.HasKey(e => new { e.CookbookId, e.Position });
        builder.Property(e => e.Position).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16).IsUnicode(false);

        builder.HasIndex(e => e.RecipeId);
        builder.HasIndex(e => new { e.UserId, e.SavedMenuId });
        builder.HasIndex(e => e.KitchenMenuId);

        // All target FKs are NO ACTION: SQL Server forbids the multiple cascade paths they would create
        // (user -> cookbook -> entry and user -> menu -> entry). Deleting a target removes its entries first.
        builder.HasOne<Recipe>().WithMany().HasForeignKey(e => e.RecipeId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<SavedMenu>().WithMany()
            .HasForeignKey(e => new { e.UserId, e.SavedMenuId })
            .HasPrincipalKey(m => new { m.UserId, m.MenuId })
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<KitchenMenu>().WithMany().HasForeignKey(e => e.KitchenMenuId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class MealPlanEntryConfiguration : IEntityTypeConfiguration<MealPlanEntry>
{
    public void Configure(EntityTypeBuilder<MealPlanEntry> builder)
    {
        builder.ToTable("MealPlanEntries", t => t.HasCheckConstraint("CK_MealPlanEntries_OneTarget", KitchenTargets.CheckSql));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Date).HasColumnType("date");
        builder.Property(e => e.Time).HasColumnType("time(0)");
        builder.Property(e => e.Slot).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(e => e.CreatedAt).HasColumnType("datetime2");

        builder.HasIndex(e => new { e.UserId, e.Date });
        builder.HasIndex(e => e.RecipeId);
        builder.HasIndex(e => new { e.UserId, e.SavedMenuId });
        builder.HasIndex(e => e.KitchenMenuId);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(e => e.RecipeId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<SavedMenu>().WithMany()
            .HasForeignKey(e => new { e.UserId, e.SavedMenuId })
            .HasPrincipalKey(m => new { m.UserId, m.MenuId })
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<KitchenMenu>().WithMany().HasForeignKey(e => e.KitchenMenuId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal static class KitchenTargets
{
    /// <summary>Exactly one target column is set, and it is the one <c>Kind</c> names.</summary>
    public const string CheckSql =
        "([Kind] = 'Recipe' AND [RecipeId] IS NOT NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NULL) " +
        "OR ([Kind] = 'SavedMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NOT NULL AND [KitchenMenuId] IS NULL) " +
        "OR ([Kind] = 'KitchenMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NOT NULL)";
}
