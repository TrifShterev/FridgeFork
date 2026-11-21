using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// A user's saved recipes and saved menus. Every statement is scoped to the owner's id and commits on its own, on a
/// private context, so pending changes of the request's shared context are never saved as a side effect.
/// <para>
/// Saves and the plan sync run in one transaction whose first statement locks the user's <c>AspNetUsers</c> row
/// (<c>UPDLOCK, HOLDLOCK</c>, the one fixed lock order shared with the fridge and scan stores), so two concurrent saves of
/// one user queue instead of both passing the cap, and a save racing a plan sync sees either state, never half of it.
/// They run through the execution strategy, which repeats the whole unit on a transient failure. Hidden rows
/// (<c>HiddenAt</c> set) are never listed or counted. All values are SQL parameters.
/// </para>
/// </summary>
public sealed class SavedItemsStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : ISavedItemsStore
{
    private const int UniqueIndexViolation = SqlErrors.UniqueIndexViolation;
    private const int UniqueConstraintViolation = SqlErrors.UniqueConstraintViolation;
    private const int ForeignKeyViolation = SqlErrors.ForeignKeyViolation;

    public async Task<SaveOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(ct => SaveRecipeOnceAsync(db, userId, recipeId, limit, now, ct), cancellationToken);
        }
        catch (Exception ex) when (SqlNumber(ex) is UniqueIndexViolation or UniqueConstraintViolation)
        {
            return SaveOutcome.AlreadySaved;
        }
        catch (Exception ex) when (SqlNumber(ex) is ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex, recipeId);
        }
    }

    public async Task<bool> RemoveRecipeAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var removed = await db.SavedRecipes
            .Where(s => s.UserId == userId && s.RecipeId == recipeId)
            .ExecuteDeleteAsync(cancellationToken);
        return removed > 0;
    }

    public async Task<int> CountRecipesAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.SavedRecipes.AsNoTracking()
            .CountAsync(
                s => s.UserId == userId && s.HiddenAt == null && !db.Recipes.Any(r => r.Id == s.RecipeId && r.Origin == Origin.User && r.AuthorId == s.UserId),
                cancellationToken);
    }

    public async Task<SaveOutcome> SaveMenuAsync(SavedMenuEntry entry, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(ct => SaveMenuOnceAsync(db, entry, limit, now, ct), cancellationToken);
        }
        catch (Exception ex) when (SqlNumber(ex) is UniqueIndexViolation or UniqueConstraintViolation)
        {
            return SaveOutcome.AlreadySaved;
        }
        catch (Exception ex) when (SqlNumber(ex) is ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex, entry.MainId);
        }
    }

    public async Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var menu = db.SavedMenus.Where(m => m.UserId == userId && m.MenuId == menuId);
                // Cookbook and plan entries point at the menu with NO ACTION: they go first, in the same transaction.
                await KitchenDependents.DeleteForSavedMenusAsync(db, menu, ct);
                var removed = await menu.ExecuteDeleteAsync(ct);
                await tx.CommitAsync(ct);
                return removed > 0;
            },
            cancellationToken);
    }

    public async Task<bool> RenameMenuAsync(Guid userId, Guid menuId, string? name, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        // Matched rows count (not changed rows), so an unchanged name still answers true.
        var matched = await db.SavedMenus
            .Where(m => m.UserId == userId && m.MenuId == menuId && m.HiddenAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Name, name), cancellationToken);
        return matched > 0;
    }

    public async Task<int> CountMenusAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.SavedMenus.AsNoTracking().CountAsync(m => m.UserId == userId && m.HiddenAt == null, cancellationToken);
    }

    public async Task<HiddenSavedCount> HiddenCountAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var recipes = await db.SavedRecipes.AsNoTracking().CountAsync(s => s.UserId == userId && s.HiddenAt != null, cancellationToken);
        var menus = await db.SavedMenus.AsNoTracking().CountAsync(m => m.UserId == userId && m.HiddenAt != null, cancellationToken);
        return new HiddenSavedCount(recipes, menus);
    }

    public async Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);

        var recipes = await db.SavedRecipes
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.HiddenAt == null)
            .OrderByDescending(s => s.SavedAt)
            .ThenBy(s => s.RecipeId)
            .Select(s => new SavedRecipeRecord(
                s.RecipeId,
                s.SavedAt,
                db.Recipes.Any(r => r.Id == s.RecipeId && r.Origin == Origin.User && r.AuthorId == s.UserId)))
            .ToListAsync(cancellationToken);

        var menus = await db.SavedMenus
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.HiddenAt == null)
            .OrderByDescending(m => m.SavedAt)
            .ThenBy(m => m.MenuId)
            .Select(m => new SavedMenuRecord(m.MenuId, m.StarterId, m.MainId, m.DessertId, m.Theme, m.SavedAt, m.Name))
            .ToListAsync(cancellationToken);

        return new SavedItems(recipes, menus);
    }

    public async Task<PlanSyncResult> SyncPlanAsync(Guid userId, RoleLevel level, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (level is < RoleLevel.User or > RoleLevel.SuperAdmin)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "A plan sync needs a level from User up.");
        }

        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(ct => SyncPlanOnceAsync(db, userId, level, nowUtc, ct), cancellationToken);
    }

    // ----- units of work -----

    private static async Task<SaveOutcome> SaveRecipeOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        Guid recipeId,
        int? limit,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await UserFridgeStore.LockUserAsync(db, userId, cancellationToken);

        var existing = await db.SavedRecipes
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.RecipeId == recipeId)
            .Select(s => new { s.HiddenAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { HiddenAt: null })
        {
            return SaveOutcome.AlreadySaved;
        }

        if (limit is { } cap)
        {
            var visible = await db.SavedRecipes.AsNoTracking()
                .CountAsync(
                    s => s.UserId == userId && s.HiddenAt == null
                        && !db.Recipes.Any(r => r.Id == s.RecipeId && r.Origin == Origin.User && r.AuthorId == s.UserId),
                    cancellationToken);
            if (visible >= cap)
            {
                return SaveOutcome.LimitReached;
            }
        }

        if (existing is not null)
        {
            await db.SavedRecipes
                .Where(s => s.UserId == userId && s.RecipeId == recipeId)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(s => s.HiddenAt, (DateTime?)null).SetProperty(s => s.HiddenFromPlan, (string?)null),
                    cancellationToken);
        }
        else
        {
            db.SavedRecipes.Add(new SavedRecipe { UserId = userId, RecipeId = recipeId, SavedAt = now });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return SaveOutcome.Saved;
    }

    private static async Task<SaveOutcome> SaveMenuOnceAsync(
        FridgeForkDbContext db,
        SavedMenuEntry entry,
        int? limit,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var userId = entry.UserId;
        await UserFridgeStore.LockUserAsync(db, userId, cancellationToken);

        var existing = await db.SavedMenus
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.MenuId == entry.MenuId)
            .Select(m => new { m.HiddenAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { HiddenAt: null })
        {
            return SaveOutcome.AlreadySaved;
        }

        if (limit is { } cap)
        {
            var visible = await db.SavedMenus.AsNoTracking()
                .CountAsync(m => m.UserId == userId && m.HiddenAt == null, cancellationToken);
            if (visible >= cap)
            {
                return SaveOutcome.LimitReached;
            }
        }

        if (existing is not null)
        {
            await db.SavedMenus
                .Where(m => m.UserId == userId && m.MenuId == entry.MenuId)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(m => m.HiddenAt, (DateTime?)null).SetProperty(m => m.HiddenFromPlan, (string?)null),
                    cancellationToken);
        }
        else
        {
            db.SavedMenus.Add(new SavedMenu
            {
                UserId = userId,
                MenuId = entry.MenuId,
                StarterId = entry.StarterId,
                MainId = entry.MainId,
                DessertId = entry.DessertId,
                Theme = entry.Theme,
                SavedAt = now,
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return SaveOutcome.Saved;
    }

    private static async Task<PlanSyncResult> SyncPlanOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        RoleLevel level,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await UserFridgeStore.LockUserAsync(db, userId, cancellationToken);

        var account = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.SavedItemsPlan })
            .FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return PlanSyncResult.Unchanged;
        }

        var newPlan = level.ToString();
        var storedLevel = account.SavedItemsPlan is null ? RoleLevel.None : Roles.LevelOf([account.SavedItemsPlan]);
        if (storedLevel == RoleLevel.None)
        {
            await StorePlanAsync(db, userId, newPlan, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new PlanSyncResult(PlanSyncKind.Recorded, 0, 0);
        }

        if (storedLevel == level)
        {
            return PlanSyncResult.Unchanged;
        }

        PlanSyncResult result;
        if (level < storedLevel)
        {
            var previous = storedLevel.ToString();
            var recipes = await db.SavedRecipes
                .Where(s => s.UserId == userId && s.HiddenAt == null
                    && !db.Recipes.Any(r => r.Id == s.RecipeId && r.Origin == Origin.User && r.AuthorId == s.UserId))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(s => s.HiddenAt, (DateTime?)nowUtc).SetProperty(s => s.HiddenFromPlan, (string?)previous),
                    cancellationToken);
            var menus = await db.SavedMenus
                .Where(m => m.UserId == userId && m.HiddenAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(m => m.HiddenAt, (DateTime?)nowUtc).SetProperty(m => m.HiddenFromPlan, (string?)previous),
                    cancellationToken);
            await db.KitchenMenus
                .Where(m => m.UserId == userId && m.HiddenAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(m => m.HiddenAt, (DateTime?)nowUtc).SetProperty(m => m.HiddenFromPlan, (string?)previous),
                    cancellationToken);
            await db.Cookbooks
                .Where(c => c.UserId == userId && c.HiddenAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(c => c.HiddenAt, (DateTime?)nowUtc).SetProperty(c => c.HiddenFromPlan, (string?)previous),
                    cancellationToken);
            // Every extra fridge is hidden and un-flagged first; only then is the main fridge flagged active (the
            // filtered unique index on IsActive allows one flagged row at a time).
            await db.Fridges
                .Where(f => f.UserId == userId && !f.IsMain && f.HiddenAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(f => f.HiddenAt, (DateTime?)nowUtc)
                        .SetProperty(f => f.HiddenFromPlan, (string?)previous)
                        .SetProperty(f => f.IsActive, false),
                    cancellationToken);
            await db.Fridges
                .Where(f => f.UserId == userId && f.IsMain && !f.IsActive)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.IsActive, true), cancellationToken);
            result = new PlanSyncResult(PlanSyncKind.Hidden, recipes, menus);
        }
        else
        {
            // Rows hidden from a plan at or below the new level come back (a row without a plan name always does).
            var qualifying = Enum.GetValues<RoleLevel>()
                .Where(l => l >= RoleLevel.User && l <= level)
                .Select(l => l.ToString())
                .ToList();
            var recipes = await db.SavedRecipes
                .Where(s => s.UserId == userId && s.HiddenAt != null
                    && (s.HiddenFromPlan == null || qualifying.Contains(s.HiddenFromPlan)))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(s => s.HiddenAt, (DateTime?)null).SetProperty(s => s.HiddenFromPlan, (string?)null),
                    cancellationToken);
            var menus = await db.SavedMenus
                .Where(m => m.UserId == userId && m.HiddenAt != null
                    && (m.HiddenFromPlan == null || qualifying.Contains(m.HiddenFromPlan)))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(m => m.HiddenAt, (DateTime?)null).SetProperty(m => m.HiddenFromPlan, (string?)null),
                    cancellationToken);
            await db.KitchenMenus
                .Where(m => m.UserId == userId && m.HiddenAt != null
                    && (m.HiddenFromPlan == null || qualifying.Contains(m.HiddenFromPlan)))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(m => m.HiddenAt, (DateTime?)null).SetProperty(m => m.HiddenFromPlan, (string?)null),
                    cancellationToken);
            await db.Cookbooks
                .Where(c => c.UserId == userId && c.HiddenAt != null
                    && (c.HiddenFromPlan == null || qualifying.Contains(c.HiddenFromPlan)))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(c => c.HiddenAt, (DateTime?)null).SetProperty(c => c.HiddenFromPlan, (string?)null),
                    cancellationToken);
            // Extra fridges come back inactive; the main fridge stays the active one.
            await db.Fridges
                .Where(f => f.UserId == userId && !f.IsMain && f.HiddenAt != null
                    && (f.HiddenFromPlan == null || qualifying.Contains(f.HiddenFromPlan)))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(f => f.HiddenAt, (DateTime?)null)
                        .SetProperty(f => f.HiddenFromPlan, (string?)null)
                        .SetProperty(f => f.IsActive, false),
                    cancellationToken);
            result = new PlanSyncResult(PlanSyncKind.Restored, recipes, menus);
        }

        await StorePlanAsync(db, userId, newPlan, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static Task StorePlanAsync(FridgeForkDbContext db, Guid userId, string plan, CancellationToken cancellationToken) =>
        db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.SavedItemsPlan, (string?)plan), cancellationToken);

    private static int? SqlNumber(Exception ex) => SqlErrors.Number(ex);

    // A foreign-key violation means the user or a recipe no longer exists; the constraint name tells which.
    private static EntityNotFoundException ForeignKeyNotFound(Exception ex, Guid recipeId)
    {
        var message = (ex.InnerException ?? ex).Message;
        return message.Contains("AspNetUsers", StringComparison.Ordinal)
            ? new EntityNotFoundException("User", "current")
            : new EntityNotFoundException("Recipe", recipeId.ToString());
    }
}
