using FridgeFork.Domain.Auth;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Organizations;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence.Conventions;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The FridgeFork database: catalogue, user data, moderation and the Identity schema.
/// Text is nvarchar; the database collation is <see cref="DatabaseCollation"/> (accent- and case-insensitive).
/// </summary>
public class FridgeForkDbContext(DbContextOptions<FridgeForkDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    /// <summary>Accent- and case-insensitive, for admin search. Set when the database is created.</summary>
    public const string DatabaseCollation = "Latin1_General_100_CI_AI";

    /// <summary>Exact, ordinal comparison for import keys and hashes (the CI_AI collation treats "й" as "и").</summary>
    public const string BinaryCollation = "Latin1_General_100_BIN2";

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductTranslation> ProductTranslations => Set<ProductTranslation>();

    public DbSet<Recipe> Recipes => Set<Recipe>();

    public DbSet<RecipeTranslation> RecipeTranslations => Set<RecipeTranslation>();

    public DbSet<RecipeIngredient> RecipeIngredients => Set<RecipeIngredient>();

    public DbSet<RecipeIngredientTranslation> RecipeIngredientTranslations => Set<RecipeIngredientTranslation>();

    public DbSet<RecipeStep> RecipeSteps => Set<RecipeStep>();

    public DbSet<RecipeStepTranslation> RecipeStepTranslations => Set<RecipeStepTranslation>();

    public DbSet<UserFridgeItem> UserFridgeItems => Set<UserFridgeItem>();

    public DbSet<FridgeScan> FridgeScans => Set<FridgeScan>();

    public DbSet<FridgeScanDetection> FridgeScanDetections => Set<FridgeScanDetection>();

    public DbSet<Fridge> Fridges => Set<Fridge>();

    public DbSet<SavedRecipe> SavedRecipes => Set<SavedRecipe>();

    public DbSet<RecipeRating> RecipeRatings => Set<RecipeRating>();

    public DbSet<SavedMenu> SavedMenus => Set<SavedMenu>();

    public DbSet<KitchenMenu> KitchenMenus => Set<KitchenMenu>();

    public DbSet<KitchenMenuItem> KitchenMenuItems => Set<KitchenMenuItem>();

    public DbSet<Cookbook> Cookbooks => Set<Cookbook>();

    public DbSet<CookbookEntry> CookbookEntries => Set<CookbookEntry>();

    public DbSet<MealPlanEntry> MealPlanEntries => Set<MealPlanEntry>();

    public DbSet<SpinUse> SpinUses => Set<SpinUse>();

    public DbSet<ShoppingListItem> ShoppingListItems => Set<ShoppingListItem>();

    public DbSet<ShoppingListItemSource> ShoppingListItemSources => Set<ShoppingListItemSource>();

    public DbSet<ShoppingListRecipe> ShoppingListRecipes => Set<ShoppingListRecipe>();

    public DbSet<UserRecipeSubmission> UserRecipeSubmissions => Set<UserRecipeSubmission>();

    public DbSet<UserConsent> UserConsents => Set<UserConsent>();

    public DbSet<Comment> Comments => Set<Comment>();


    public DbSet<ApprovalBatch> ApprovalBatches => Set<ApprovalBatch>();

    public DbSet<RecipeRevision> RecipeRevisions => Set<RecipeRevision>();

    public DbSet<Report> Reports => Set<Report>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<SubscriptionPayment> SubscriptionPayments => Set<SubscriptionPayment>();

    public DbSet<ImmediateStartConsent> ImmediateStartConsents => Set<ImmediateStartConsent>();

    public DbSet<WithdrawalRequest> WithdrawalRequests => Set<WithdrawalRequest>();

    public DbSet<Refund> Refunds => Set<Refund>();

    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();

    public DbSet<RenewalReminderClaim> RenewalReminderClaims => Set<RenewalReminderClaim>();

    public DbSet<FridgeFork.Domain.Retailers.Retailer> Retailers => Set<FridgeFork.Domain.Retailers.Retailer>();
    public DbSet<FridgeFork.Domain.Retailers.RetailerAccessGrant> RetailerAccessGrants => Set<FridgeFork.Domain.Retailers.RetailerAccessGrant>();
    public DbSet<FridgeFork.Domain.Retailers.UserShoppingPreference> UserShoppingPreferences => Set<FridgeFork.Domain.Retailers.UserShoppingPreference>();
    public DbSet<FridgeFork.Domain.Features.FeatureSwitch> FeatureSwitches => Set<FridgeFork.Domain.Features.FeatureSwitch>();
    public DbSet<FridgeFork.Domain.Features.OrganizationFeatureOverride> OrganizationFeatureOverrides => Set<FridgeFork.Domain.Features.OrganizationFeatureOverride>();
    public DbSet<FridgeFork.Domain.Ai.AiModel> AiModels => Set<FridgeFork.Domain.Ai.AiModel>();
    public DbSet<FridgeFork.Domain.Ai.AiFeatureRoute> AiFeatureRoutes => Set<FridgeFork.Domain.Ai.AiFeatureRoute>();
    public DbSet<FridgeFork.Domain.Ai.AiSettings> AiSettings => Set<FridgeFork.Domain.Ai.AiSettings>();
    public DbSet<FridgeFork.Domain.Ai.AiCallLog> AiCallLogs => Set<FridgeFork.Domain.Ai.AiCallLog>();
    public DbSet<FridgeFork.Domain.Ai.AiModelTestRun> AiModelTestRuns => Set<FridgeFork.Domain.Ai.AiModelTestRun>();

    public DbSet<NutritionSource> NutritionSources => Set<NutritionSource>();

    public DbSet<FoodNutrition> FoodNutrition => Set<FoodNutrition>();

    public DbSet<FoodNutritionName> FoodNutritionNames => Set<FoodNutritionName>();

    public DbSet<FoodPortion> FoodPortions => Set<FoodPortion>();

    public DbSet<ProductNutritionProfile> ProductNutritionProfiles => Set<ProductNutritionProfile>();

    public DbSet<ProductUnitWeight> ProductUnitWeights => Set<ProductUnitWeight>();

    public DbSet<RecipeNutrition> RecipeNutrition => Set<RecipeNutrition>();

    public DbSet<RecipeNutritionHistory> RecipeNutritionHistory => Set<RecipeNutritionHistory>();

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>The ASP.NET Core Data Protection key ring, so it survives restarts. No personal data.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.UseCollation(DatabaseCollation);
        builder.ApplyConfigurationsFromAssembly(typeof(FridgeForkDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        base.ConfigureConventions(configurationBuilder);

        // Every DateTime is UTC: stored as datetime2, read back with Kind = Utc.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();

        // Enums are stored by name: readable in SQL and safe to reorder.
        configurationBuilder.Properties<Language>().HaveConversion<string>().HaveMaxLength(2).AreUnicode(false);
        configurationBuilder.Properties<Unit>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<TranslationStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ProductCategory>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ProductStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<Course>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<Difficulty>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<Origin>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ContentSource>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<Visibility>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ClassificationStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ApprovalScope>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<RevisionStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ReportStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<FoodState>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<NutritionMatchStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<NutritionMatchMethod>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<DensitySource>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<UnitWeightSource>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<UnitWeightStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<NutritionStatus>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<NutritionTrigger>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
        configurationBuilder.Properties<ServingsSource>().HaveConversion<string>().HaveMaxLength(16).AreUnicode(false);
    }
}
