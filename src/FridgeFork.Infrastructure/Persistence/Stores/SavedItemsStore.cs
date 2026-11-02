using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Users;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// A user's saved recipes and saved menus. Every statement is scoped to the owner's id and commits on its own, on a
/// private context, so pending changes of the request's shared context are never saved as a side effect.
/// <para>
/// The recipe cap is enforced inside one INSERT ... SELECT statement. Its count and its existence probe take
/// <c>UPDLOCK, HOLDLOCK</c> range locks on the user's rows, which two concurrent saves of the same user cannot hold
/// together, so they queue instead of both passing the check (and, unlike a serializable read-then-insert, do not
/// deadlock on a lock upgrade). All values are SQL parameters.
/// </para>
/// </summary>
public sealed class SavedItemsStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : ISavedItemsStore
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;
    private const int ForeignKeyViolation = 547;

    public async Task<SaveRecipeOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        try
        {
            var inserted = limit is { } cap
                ? await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO SavedRecipes (UserId, RecipeId, SavedAt)
                    SELECT {userId}, {recipeId}, {now}
                    WHERE NOT EXISTS (SELECT 1 FROM SavedRecipes WITH (UPDLOCK, HOLDLOCK) WHERE UserId = {userId} AND RecipeId = {recipeId})
                      AND (SELECT COUNT(*) FROM SavedRecipes WITH (UPDLOCK, HOLDLOCK) WHERE UserId = {userId}) < {cap}
                    """,
                    cancellationToken)
                : await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO SavedRecipes (UserId, RecipeId, SavedAt)
                    SELECT {userId}, {recipeId}, {now}
                    WHERE NOT EXISTS (SELECT 1 FROM SavedRecipes WITH (UPDLOCK, HOLDLOCK) WHERE UserId = {userId} AND RecipeId = {recipeId})
                    """,
                    cancellationToken);

            if (inserted > 0)
            {
                return SaveRecipeOutcome.Saved;
            }

            // Nothing inserted: either the recipe was already saved, or the cap blocked it.
            var alreadySaved = await db.SavedRecipes
                .AsNoTracking()
                .AnyAsync(s => s.UserId == userId && s.RecipeId == recipeId, cancellationToken);
            return alreadySaved ? SaveRecipeOutcome.AlreadySaved : SaveRecipeOutcome.LimitReached;
        }
        catch (Exception ex) when (SqlNumber(ex) is UniqueIndexViolation or UniqueConstraintViolation)
        {
            return SaveRecipeOutcome.AlreadySaved;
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
        return await db.SavedRecipes.AsNoTracking().CountAsync(s => s.UserId == userId, cancellationToken);
    }

    public async Task<bool> SaveMenuAsync(SavedMenuEntry menu, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(menu);

        await using var db = new FridgeForkDbContext(options);
        var exists = await db.SavedMenus
            .AsNoTracking()
            .AnyAsync(m => m.UserId == menu.UserId && m.MenuId == menu.MenuId, cancellationToken);
        if (exists)
        {
            return false;
        }

        db.SavedMenus.Add(new SavedMenu
        {
            UserId = menu.UserId,
            MenuId = menu.MenuId,
            StarterId = menu.StarterId,
            MainId = menu.MainId,
            DessertId = menu.DessertId,
            Theme = menu.Theme,
            SavedAt = time.GetUtcNow().UtcDateTime,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (SqlNumber(ex) is UniqueIndexViolation or UniqueConstraintViolation)
        {
            return false;
        }
        catch (DbUpdateException ex) when (SqlNumber(ex) is ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex, menu.MainId);
        }
    }

    public async Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var removed = await db.SavedMenus
            .Where(m => m.UserId == userId && m.MenuId == menuId)
            .ExecuteDeleteAsync(cancellationToken);
        return removed > 0;
    }

    public async Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);

        var recipes = await db.SavedRecipes
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.SavedAt)
            .ThenBy(s => s.RecipeId)
            .Select(s => new SavedRecipeRecord(s.RecipeId, s.SavedAt))
            .ToListAsync(cancellationToken);

        var menus = await db.SavedMenus
            .AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderByDescending(m => m.SavedAt)
            .ThenBy(m => m.MenuId)
            .Select(m => new SavedMenuRecord(m.MenuId, m.StarterId, m.MainId, m.DessertId, m.Theme, m.SavedAt))
            .ToListAsync(cancellationToken);

        return new SavedItems(recipes, menus);
    }

    private static int? SqlNumber(Exception ex) =>
        ex switch
        {
            SqlException sql => sql.Number,
            _ => ex.InnerException is SqlException inner ? inner.Number : null,
        };

    // A foreign-key violation means the user or a recipe no longer exists; the constraint name tells which.
    private static EntityNotFoundException ForeignKeyNotFound(Exception ex, Guid recipeId)
    {
        var message = (ex.InnerException ?? ex).Message;
        return message.Contains("AspNetUsers", StringComparison.Ordinal)
            ? new EntityNotFoundException("User", "current")
            : new EntityNotFoundException("Recipe", recipeId.ToString());
    }
}
