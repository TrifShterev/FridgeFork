using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="FridgeForkDbContext"/> (and, from Phase 2, the persistence port implementations).
    /// Reads <c>ConnectionStrings:FridgeFork</c> lazily: registration never touches the database and does not
    /// throw when the connection string is missing (build-time OpenAPI generation runs it without one).
    /// Resolving the context without a connection string throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddDbContext<FridgeForkDbContext>(options =>
        {
            var connectionString = configuration.GetConnectionString(FridgeForkSqlServer.ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"The connection string 'ConnectionStrings:{FridgeForkSqlServer.ConnectionStringName}' is not configured.");
            }

            options.UseFridgeForkSqlServer(connectionString);
        });

        // Port implementations. All scoped; none touches the database while registering.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ICatalogueReader, CatalogueReader>();
        services.AddScoped<IRecipeDetailReader, RecipeDetailReader>();
        services.AddScoped<IReviewQueueReader, ReviewQueueReader>();
        services.AddScoped<IProductAllergenStore, ProductAllergenStore>();
        services.AddScoped<ITranslationApprovalStore, TranslationApprovalStore>();
        services.AddScoped<IAdminRecipeStore, AdminRecipeStore>();
        services.AddScoped<IAdminRecipeSearch, AdminRecipeSearch>();
        services.AddScoped<IAdminRecipeEditor, AdminRecipeEditor>();
        services.AddScoped<IGoLiveStatsReader, GoLiveStatsReader>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        services.AddScoped<FridgeFork.Application.Translation.Ai.Routing.IAiConfigStore, AiConfigStore>();
        services.AddScoped<FridgeFork.Application.Translation.Ai.Routing.IAiUsageRecorder, AiUsageRecorder>();
        services.AddScoped<FridgeFork.Application.Translation.Ai.Routing.IAiUsageReader, AiUsageReader>();
        services.AddScoped<FridgeFork.Application.Translation.Ai.Routing.IAiModelTestStore, AiModelTestStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Ai.IAiCallLogRetention, AiCallLogRetention>();
        services.AddScoped<ISavedItemsStore, SavedItemsStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Ratings.IRecipeRatingStore, RecipeRatingStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Saved.IOwnRecipeCardReader, OwnRecipeCardReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Kitchen.IKitchenMenuStore, KitchenMenuStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Kitchen.ICookbookStore, CookbookStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Kitchen.IMealPlanStore, MealPlanStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Kitchen.IKitchenTargetReader, KitchenTargetReader>();
        services.AddScoped<IShoppingListStore, ShoppingListStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Retailers.IRetailerStore, RetailerStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Retailers.IRetailerGrantStore, RetailerGrantStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Retailers.IUserShoppingPreferenceStore, UserShoppingPreferenceStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Retailers.IShopHintStore, ShopHintStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Features.IFeatureSwitchStore, FeatureSwitchStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Fridge.IUserFridgeStore, UserFridgeStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Fridge.IFridgeStore, FridgeStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Users.IUserDataExportStore, UserDataExportStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Auditing.IAuditLogReader, AuditLogReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Fridge.IFridgeScanStore, FridgeScanStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Spins.ISpinUsageStore, SpinUsageStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Users.IUserContentEraser, UserContentEraser>();
        services.AddScoped<IRecipeIngredientReader, RecipeIngredientReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.UserRecipes.IUserRecipeStore, UserRecipeStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.UserRecipes.IUserSubmissionReader, UserSubmissionReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Comments.ICommentStore, CommentStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Comments.ICommentReader, CommentReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Comments.IRecipeCommentCountReader, RecipeCommentCountReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Comments.ICommentRecipientsReader, CommentRecipientsReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.RecipeImages.IRecipeImageQueue, RecipeImageQueue>();
        services.AddScoped<FridgeFork.Application.Abstractions.Companies.IOrganizationStore, OrganizationStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Companies.ICompanyDirectory, CompanyDirectory>();
        services.AddScoped<FridgeFork.Application.Abstractions.Companies.IFridgeItemStore, FridgeItemStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Companies.ICompanySubmissionReader, CompanySubmissionReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Companies.ICompanyRecipeReader, CompanyRecipeReader>();

        services.AddScoped<FridgeFork.Application.Abstractions.Billing.IBillingStore, BillingStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.INutritionInputReader, NutritionInputReader>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.IRecipeNutritionStore, RecipeNutritionStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.IRecipeNutritionAdminStore, RecipeNutritionAdminStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.IRecipeNutritionReviewStore, RecipeNutritionReviewStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.INutritionReviewStore, NutritionReviewStore>();
        services.AddScoped<FridgeFork.Application.Abstractions.Nutrition.IFoodNutritionSearch, FoodNutritionSearch>();
        // The candidate-search food index: built lazily on first use (never at start-up), rebuilt after 10 minutes.
        services.AddSingleton<NutritionFoodIndexCache>();
        // The yield factors (embedded db/catalogue/cooking-yields.json), read on first use.
        services.AddSingleton(_ => CookingYieldTableLoader.Load());

        return services;
    }
}
