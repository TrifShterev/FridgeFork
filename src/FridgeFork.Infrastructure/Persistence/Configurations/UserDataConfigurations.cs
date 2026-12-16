using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.Property(u => u.DisplayName).HasMaxLength(80);
        builder.Property(u => u.ProExpiresAt).HasColumnType("datetime2");
        builder.Property(u => u.FailedLoginWindowStartedAt).HasColumnType("datetime2");
        builder.Property(u => u.CommentEmails).HasDefaultValue(true);
        builder.Property(u => u.PhoneNumber).HasMaxLength(32);
        builder.Property(u => u.AddressLine).HasMaxLength(200);
        builder.Property(u => u.City).HasMaxLength(100);
        builder.Property(u => u.PostCode).HasMaxLength(20);
        builder.Property(u => u.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false);
        builder.Property(u => u.TwoFactorMethod).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(u => u.AvatarPresetId).HasMaxLength(40).IsUnicode(false);
        builder.Property(u => u.AvatarImageKey).HasMaxLength(200).IsUnicode(false);
        builder.Property(u => u.PlanRequestedAt).HasColumnType("datetime2");
        builder.Property(u => u.DeletedAt).HasColumnType("datetime2");
        builder.Property(u => u.SavedItemsPlan).HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(u => u.DeletedAt);

        // Enums by name, like the rest of the model. The default matters for rows that exist before the migration.
        builder.Property(u => u.AvatarKind).HasConversion<string>().HasMaxLength(16).IsUnicode(false)
            .HasDefaultValue(AvatarKind.None);
        builder.Property(u => u.RequestedPlan).HasConversion<string>().HasMaxLength(16).IsUnicode(false)
            .HasDefaultValue(RequestedPlan.None);
        builder.Property(u => u.TrialUsedAt).HasColumnType("datetime2");
        builder.Property(u => u.PriceRegion).HasConversion<string>().HasMaxLength(24).IsUnicode(false)
            .HasDefaultValue(FridgeFork.Domain.Billing.PriceRegion.Europe);
    }
}

internal sealed class UserConsentConfiguration : IEntityTypeConfiguration<UserConsent>
{
    public void Configure(EntityTypeBuilder<UserConsent> builder)
    {
        builder.ToTable("UserConsents");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(c => c.DocumentVersion).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(c => c.AcceptedAt).HasColumnType("datetime2");

        builder.HasIndex(c => new { c.UserId, c.Kind });
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserFridgeItemConfiguration : IEntityTypeConfiguration<UserFridgeItem>
{
    public void Configure(EntityTypeBuilder<UserFridgeItem> builder)
    {
        builder.ToTable("UserFridgeItems");
        builder.HasKey(f => new { f.FridgeId, f.ProductId });
        builder.ComplexProperty(f => f.Quantity, QuantityMapping.Configure);
        builder.Property(f => f.ExpiresOn).HasColumnType("date");
        builder.Property(f => f.Source).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(f => f.AddedAt).HasColumnType("datetime2");

        // One cascade path only: User -> Fridge -> Item.
        builder.HasOne<Fridge>().WithMany(f => f.Items).HasForeignKey(f => f.FridgeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Product>().WithMany().HasForeignKey(f => f.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FridgeConfiguration : IEntityTypeConfiguration<Fridge>
{
    public void Configure(EntityTypeBuilder<Fridge> builder)
    {
        builder.ToTable("Fridges");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Name).HasMaxLength(Fridge.NameMaxLength);
        builder.Property(f => f.CreatedAt).HasColumnType("datetime2");
        builder.Property(f => f.UpdatedAt).HasColumnType("datetime2");
        builder.Property(f => f.HiddenAt).HasColumnType("datetime2");
        builder.Property(f => f.HiddenFromPlan).HasMaxLength(16).IsUnicode(false);

        builder.HasIndex(f => new { f.UserId, f.HiddenAt });
        builder.HasIndex(f => f.UserId, "IX_Fridges_UserId_Main").IsUnique().HasFilter("[IsMain] = 1");
        builder.HasIndex(f => f.UserId, "IX_Fridges_UserId_Active").IsUnique().HasFilter("[IsActive] = 1");

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ShoppingListItemConfiguration : IEntityTypeConfiguration<ShoppingListItem>
{
    public void Configure(EntityTypeBuilder<ShoppingListItem> builder)
    {
        builder.ToTable("ShoppingListItems");
        builder.HasKey(i => new { i.UserId, i.ProductId });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Product>().WithMany().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Restrict);

        // Optional: the fridge snapshot subtracted from the total on read (all three columns null = none).
        builder.ComplexProperty(i => i.FridgeQuantity, q =>
        {
            q.Property(x => x.Amount).HasColumnName("FridgeAmount").HasPrecision(10, 3);
            q.Property(x => x.AmountMax).HasColumnName("FridgeAmountMax").HasPrecision(10, 3);
            q.Property(x => x.Unit).HasColumnName("FridgeUnit");
        });

        // The source lines have no foreign key to the user of their own: the only cascade path from the user
        // is User -> Item -> Source.
        builder.HasMany(i => i.Sources)
            .WithOne()
            .HasForeignKey(s => new { s.UserId, s.ProductId })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ShoppingListItemSourceConfiguration : IEntityTypeConfiguration<ShoppingListItemSource>
{
    public void Configure(EntityTypeBuilder<ShoppingListItemSource> builder)
    {
        builder.ToTable("ShoppingListItemSources");
        builder.HasKey(s => new { s.UserId, s.ProductId, s.RecipeId, s.Position });
        builder.ComplexProperty(s => s.Quantity, QuantityMapping.Configure);

        // CASCADE: deleting a recipe removes the lines that came from it. The importer's e2e reset hard-deletes
        // recipes, so NO ACTION would break it. SQL Server accepts both paths because they start at different
        // tables (Users -> Items -> Sources and Recipes -> Sources) and Recipes does not cascade from Users
        // (Recipe.AuthorId is NO ACTION). The foreign-key index on RecipeId makes that delete a seek.
        builder.HasOne<Recipe>().WithMany().HasForeignKey(s => s.RecipeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ShoppingListRecipeConfiguration : IEntityTypeConfiguration<ShoppingListRecipe>
{
    public void Configure(EntityTypeBuilder<ShoppingListRecipe> builder)
    {
        builder.ToTable("ShoppingListRecipes");
        builder.HasKey(r => new { r.UserId, r.RecipeId });
        builder.Property(r => r.UpdatedAt).HasColumnType("datetime2");

        // Two independent cascade paths to different parents (User, Recipe), as for the source lines.
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(r => r.RecipeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserRecipeSubmissionConfiguration : IEntityTypeConfiguration<UserRecipeSubmission>
{
    public void Configure(EntityTypeBuilder<UserRecipeSubmission> builder)
    {
        builder.ToTable("UserRecipeSubmissions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.At).HasColumnType("datetime2");

        // The daily limit counts a user's rows since a point in time.
        builder.HasIndex(s => new { s.UserId, s.At });
        builder.HasIndex(s => s.RecipeId);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);

        // SET NULL: a recipe deleted for good leaves the row, so the attempt still counts toward the limit.
        // The two parents are unrelated tables (Recipes does not cascade from Users), so there is no cascade cycle.
        builder.HasOne<Recipe>().WithMany().HasForeignKey(s => s.RecipeId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class SavedRecipeConfiguration : IEntityTypeConfiguration<SavedRecipe>
{
    public void Configure(EntityTypeBuilder<SavedRecipe> builder)
    {
        builder.ToTable("SavedRecipes");
        builder.HasKey(s => new { s.UserId, s.RecipeId });
        builder.Property(s => s.HiddenAt).HasColumnType("datetime2");
        builder.Property(s => s.HiddenFromPlan).HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(s => new { s.UserId, s.HiddenAt });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(s => s.RecipeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecipeRatingConfiguration : IEntityTypeConfiguration<RecipeRating>
{
    public void Configure(EntityTypeBuilder<RecipeRating> builder)
    {
        builder.ToTable("RecipeRatings", t => t.HasCheckConstraint("CK_RecipeRatings_Stars", "[Stars] BETWEEN 1 AND 5"));
        builder.HasKey(r => new { r.UserId, r.RecipeId });
        builder.Property(r => r.CreatedAt).HasColumnType("datetime2");
        builder.Property(r => r.UpdatedAt).HasColumnType("datetime2");

        // The totals aggregate by recipe: a covering index (RecipeId, Stars) also serves the FK cascade from Recipes.
        builder.HasIndex(r => r.RecipeId).IncludeProperties(r => r.Stars);

        // Two independent cascade paths to different parents (User, Recipe), as for SavedRecipe.
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(r => r.RecipeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SpinUseConfiguration: IEntityTypeConfiguration<SpinUse>
{
    public void Configure(EntityTypeBuilder<SpinUse> builder)
    {
        builder.ToTable("SpinUses");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).UseIdentityColumn();
        builder.Property(s => s.Kind).HasMaxLength(8).IsUnicode(false).IsRequired();
        builder.Property(s => s.QueryKey).HasColumnType("binary(32)").IsRequired();
        builder.Property(s => s.At).HasColumnType("datetime2");

        // Window count and oldest per kind; same-search lookup.
        builder.HasIndex(s => new { s.UserId, s.Kind, s.At });
        builder.HasIndex(s => new { s.UserId, s.Kind, s.QueryKey, s.Round, s.At });
        // Retention purge by date alone.
        builder.HasIndex(s => s.At);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SavedMenuConfiguration : IEntityTypeConfiguration<SavedMenu>
{
    public void Configure(EntityTypeBuilder<SavedMenu> builder)
    {
        builder.ToTable("SavedMenus");
        builder.HasKey(m => new { m.UserId, m.MenuId });
        builder.Property(m => m.Theme).HasMaxLength(60);
        builder.Property(m => m.Name).HasMaxLength(80);
        builder.Property(m => m.HiddenAt).HasColumnType("datetime2");
        builder.Property(m => m.HiddenFromPlan).HasMaxLength(16).IsUnicode(false);
        builder.HasIndex(m => new { m.UserId, m.HiddenAt });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);

        // NO ACTION: SQL Server forbids three cascade paths from Recipes. Deleting a recipe
        // must delete the saved menus that reference it first.
        builder.HasOne<Recipe>().WithMany().HasForeignKey(m => m.StarterId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(m => m.MainId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(m => m.DessertId).OnDelete(DeleteBehavior.NoAction);
    }
}
