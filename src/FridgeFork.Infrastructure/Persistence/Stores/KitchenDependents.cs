using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The kitchen tables point at recipes, saved menus and custom menus with NO ACTION foreign keys (SQL Server forbids the
/// cascade paths). Every hard delete of those parents calls these first. Set-based, no transaction of its own:
/// callers run them inside theirs.
/// </summary>
internal static class KitchenDependents
{
    /// <summary>Removes menu items, cookbook entries and plan entries that point at the given recipes.</summary>
    public static async Task DeleteForRecipesAsync(FridgeForkDbContext db, IQueryable<Guid> recipeIds, CancellationToken ct)
    {
        await db.KitchenMenuItems.Where(i => recipeIds.Contains(i.RecipeId)).ExecuteDeleteAsync(ct);
        await db.CookbookEntries.Where(e => e.RecipeId != null && recipeIds.Contains(e.RecipeId.Value)).ExecuteDeleteAsync(ct);
        await db.MealPlanEntries.Where(e => e.RecipeId != null && recipeIds.Contains(e.RecipeId.Value)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Removes the cookbook and plan entries that point at the given saved menus (rows of <c>SavedMenus</c>).</summary>
    public static async Task DeleteForSavedMenusAsync(
        FridgeForkDbContext db,
        IQueryable<Domain.Users.SavedMenu> menus,
        CancellationToken ct)
    {
        await db.CookbookEntries
            .Where(e => e.SavedMenuId != null && menus.Any(m => m.UserId == e.UserId && m.MenuId == e.SavedMenuId))
            .ExecuteDeleteAsync(ct);
        await db.MealPlanEntries
            .Where(e => e.SavedMenuId != null && menus.Any(m => m.UserId == e.UserId && m.MenuId == e.SavedMenuId))
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>Removes the cookbook and plan entries that point at a custom menu. The menu's own items cascade.</summary>
    public static async Task DeleteForKitchenMenuAsync(FridgeForkDbContext db, Guid kitchenMenuId, CancellationToken ct)
    {
        await db.CookbookEntries.Where(e => e.KitchenMenuId == kitchenMenuId).ExecuteDeleteAsync(ct);
        await db.MealPlanEntries.Where(e => e.KitchenMenuId == kitchenMenuId).ExecuteDeleteAsync(ct);
    }
}
