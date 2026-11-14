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
        // 1. Review history is never rewritten.
        if (await db.ApprovalBatches.AsNoTracking().AnyAsync(b => b.AdminId == userId, cancellationToken))
        {
            return UserContentErasure.AdminHistory;
        }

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
        await db.SavedMenus
            .Where(m => db.Recipes.Any(r => r.AuthorId == userId
                && (r.Id == m.StarterId || r.Id == m.MainId || r.Id == m.DessertId)))
            .ExecuteDeleteAsync(cancellationToken);

        // Translations, ingredients, steps, revisions, reports, comments, saved recipes and shopping-list lines cascade;
        // recipe submissions are set to null.
        var deleted = await db.Recipes
            .Where(r => r.AuthorId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        return new UserContentErasure(false, anonymised, deleted, imageKeys);
    }
}
