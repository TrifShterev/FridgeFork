using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Abstractions.Users;

namespace FridgeFork.Api.Catalogue;

/// <summary>
/// The persistence ports that registered handlers depend on. domain-data's <c>AddPersistence()</c> registers them;
/// until it does, Program skips DI build validation so the API (and build-time OpenAPI) still start, and only the
/// endpoints whose port is missing fail.
/// </summary>
internal static class PersistencePorts
{
    private static readonly Type[] Required =
    [
        typeof(ICatalogueReader),
        typeof(IRecipeDetailReader),
        typeof(IAdminRecipeSearch),
        typeof(IAdminRecipeEditor),
        typeof(ISavedItemsStore),
        typeof(IShoppingListStore),
        typeof(IUserFridgeStore),
        typeof(IFridgeScanStore),
        typeof(ISpinUsageStore),
        typeof(IUserContentEraser),
        typeof(IRecipeIngredientReader),
        typeof(IUserRecipeStore),
        typeof(IUserSubmissionReader),
        typeof(ICommentStore),
        typeof(ICommentReader),
        typeof(ICommentRecipientsReader),
        typeof(IRecipeImageQueue),
    ];

    public static bool AreRegistered(IServiceCollection services) => !Missing(services).Any();

    public static IEnumerable<string> Missing(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Required
            .Where(port => !services.Any(descriptor => descriptor.ServiceType == port))
            .Select(port => port.Name);
    }
}
