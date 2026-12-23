using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The persistence part of a permanent account erase. Runs on the request's scoped context, inside the transaction the
/// caller (<c>IUserAdministration.EraseAsync</c>) has opened: no transaction of its own, set-based writes only.
/// </summary>
public sealed class UserContentEraser(FridgeForkDbContext db) : IUserContentEraser
{
    public async Task<UserContentErasure> EraseUserContentAsync(Guid userId, CancellationToken cancellationToken)
    {
        // 0. Billing rows stay (accounting retention); the personal data in them is anonymised. Runs for every erase.
        await db.ImmediateStartConsents
            .Where(c => c.UserId == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(c => c.Ip, (string?)null)
                .SetProperty(c => c.UserAgent, (string?)null), cancellationToken);
        await db.WithdrawalRequests
            .Where(w => w.UserId == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(w => w.Name, (string?)null)
                .SetProperty(w => w.Email, (string?)null), cancellationToken);

        // Smart Shopping Basket personal data (also cascades with the account row; explicit so it holds if erase anonymises).
        await db.UserShoppingPreferences.Where(p => p.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.RetailerAccessGrants.Where(g => g.UserId == userId).ExecuteDeleteAsync(cancellationToken);

        // 1. Review history is never rewritten.
        if (await db.ApprovalBatches.AsNoTracking().AnyAsync(b => b.AdminId == userId, cancellationToken))
        {
            return UserContentErasure.AdminHistory;
        }

        // Accounts this user created keep existing; CreatedBy has no FK, so it is cleared here.
        await db.Users
            .Where(u => u.CreatedBy == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.CreatedBy, (Guid?)null), cancellationToken);

        // Allergen reviews stay; the reviewer id (no FK) is personal data and is cleared.
        await db.Products
            .Where(p => p.AllergensReviewedBy == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.AllergensReviewedBy, (Guid?)null), cancellationToken);

        // Nutrition reviews stay too; the reviewer id (no FK) is cleared the same way.
        await db.ProductNutritionProfiles
            .Where(p => p.ReviewedBy == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.ReviewedBy, (Guid?)null), cancellationToken);

        // Admin "hide nutrition" flags stay; the admin id (no FK) is cleared.
        await db.RecipeNutrition
            .Where(n => n.HiddenBy == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.HiddenBy, (Guid?)null), cancellationToken);

        // Accepted nutrition reviews stay; the admin id (no FK) is cleared.
        await db.RecipeNutrition
            .Where(n => n.ReviewAcceptedBy == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReviewAcceptedBy, (Guid?)null), cancellationToken);

        // 2. Public recipes (soft-deleted ones included) stay in the catalogue without an author.
        var anonymised = await db.Recipes
            .Where(r => r.AuthorId == userId && r.Visibility == Visibility.Public)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.AuthorId, (Guid?)null), cancellationToken);

        // 3. Everything else by the author goes, with what hangs off it.
        var imageKeys = await db.Recipes
            .AsNoTracking()
            .Where(r => r.AuthorId == userId && r.ImageKey != null)
            .Select(r => r.ImageKey!)
            .ToListAsync(cancellationToken);

        // Saved menus point at recipes with NO ACTION (three paths): other users' menus must go first.
        // Cookbook and plan entries that point at those menus, or at the recipes, go before either parent.
        var menusToDrop = db.SavedMenus
            .Where(m => db.Recipes.Any(r => r.AuthorId == userId
                && (r.Id == m.StarterId || r.Id == m.MainId || r.Id == m.DessertId)));
        await KitchenDependents.DeleteForSavedMenusAsync(db, menusToDrop, cancellationToken);
        await menusToDrop.ExecuteDeleteAsync(cancellationToken);

        await KitchenDependents.DeleteForRecipesAsync(
            db, db.Recipes.Where(r => r.AuthorId == userId).Select(r => r.Id), cancellationToken);

        // Translations, ingredients, steps, revisions, reports, comments, saved recipes and shopping-list lines cascade;
        // recipe submissions are set to null.
        var deleted = await db.Recipes
            .Where(r => r.AuthorId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        return new UserContentErasure(false, anonymised, deleted, imageKeys);
    }
}
