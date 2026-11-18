using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// A user's shopping list. Every statement is scoped to the owner's id and commits on its own, on a private context,
/// so pending changes of the request's shared context are never saved as a side effect.
/// <para>
/// <c>AddAsync</c> is the only multi-statement write. It runs in one transaction whose first statement reads the
/// user's items with <c>UPDLOCK, HOLDLOCK</c>: that range lock on the user's key range (also taken when the user has no
/// rows yet) is a lock two concurrent adds of the same user cannot hold together, so they queue instead of both passing
/// the cap check, and unlike a read-then-insert on a serializable transaction they do not deadlock on a lock upgrade.
/// The same lock makes a concurrent check, remove or clear of that user's items wait until the add commits. The unit
/// runs through the execution strategy (retry on transient failure is enabled), so a retry repeats it whole. Items and
/// source lines are deleted by the database cascade. All values are SQL parameters.
/// </para>
/// </summary>
public sealed class ShoppingListStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IShoppingListStore
{
    public async Task<IReadOnlyList<ShoppingListItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);

        // One statement, so items and their lines come from the same snapshot of the list.
        return await db.ShoppingListItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.AddedAt)
            .ThenBy(i => i.ProductId)
            .Select(i => new ShoppingListItemRecord(
                i.ProductId,
                i.IsManual,
                i.IsChecked,
                i.AddedAt,
                i.Sources
                    .OrderBy(s => s.RecipeId)
                    .ThenBy(s => s.Position)
                    .Select(s => new ShoppingListSourceLine(s.RecipeId, s.Position, s.Quantity))
                    .ToList())
            {
                FridgeQuantity = i.FridgeQuantity,
            })
            .ToListAsync(cancellationToken);
    }

    public Task<AddShoppingListOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        int limit,
        CancellationToken cancellationToken) =>
        AddAsync(userId, additions, limit, servingsByRecipe: null, cancellationToken);

    /// <summary>
    /// <see cref="AddAsync(Guid, IReadOnlyList{ShoppingListAddition}, int, CancellationToken)"/> that also records the
    /// servings per recipe in the same transaction. For every recipe named by a line of the additions: with an entry in
    /// <paramref name="servingsByRecipe"/> the <c>ShoppingListRecipe</c> row is created or its servings overwritten;
    /// without one it is created at the recipe's base servings, and an existing row keeps its value.
    /// </summary>
    public async Task<AddShoppingListOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        int limit,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(additions);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        EnsureDistinct(additions);

        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                ct => AddOnceAsync(db, userId, additions, limit, servingsByRecipe, now, ct),
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex, additions);
        }
    }

    public async Task<bool> SetCheckedAsync(Guid userId, Guid productId, bool isChecked, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        // One statement: the row count is the number of matching items, whether or not the value changed;
        // UpdatedAt only moves when it does.
        var matched = await db.ShoppingListItems
            .Where(i => i.UserId == userId && i.ProductId == productId)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(i => i.UpdatedAt, i => i.IsChecked == isChecked ? i.UpdatedAt : now)
                    .SetProperty(i => i.IsChecked, isChecked),
                cancellationToken);
        return matched > 0;
    }

    public async Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await InTransactionAsync(
            db,
            async ct =>
            {
                var removed = await db.ShoppingListItems
                    .Where(i => i.UserId == userId && i.ProductId == productId)
                    .ExecuteDeleteAsync(ct);
                if (removed > 0)
                {
                    await DeleteOrphanRecipesAsync(db, userId, ct);
                }

                return removed > 0;
            },
            cancellationToken);
    }

    public async Task<int> RemoveManyAsync(Guid userId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return 0;
        }

        var ids = productIds.ToArray();
        await using var db = new FridgeForkDbContext(options);
        return await InTransactionAsync(
            db,
            async ct =>
            {
                var removed = await db.ShoppingListItems
                    .Where(i => i.UserId == userId && ids.Contains(i.ProductId))
                    .ExecuteDeleteAsync(ct);
                if (removed > 0)
                {
                    await DeleteOrphanRecipesAsync(db, userId, ct);
                }

                return removed;
            },
            cancellationToken);
    }

    public async Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await InTransactionAsync(
            db,
            async ct =>
            {
                var removed = await db.ShoppingListItems
                    .Where(i => i.UserId == userId)
                    .ExecuteDeleteAsync(ct);
                await db.ShoppingListRecipes.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
                return removed;
            },
            cancellationToken);
    }

    /// <summary>
    /// Sets the servings the user wants of a recipe on the list. Returns false (nothing written) when the recipe is not
    /// on that user's list. The caller validates the range (1 to 50).
    /// </summary>
    public async Task<bool> SetServingsAsync(Guid userId, Guid recipeId, int servings, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        var matched = await db.ShoppingListRecipes
            .Where(r => r.UserId == userId && r.RecipeId == recipeId)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(r => r.UpdatedAt, r => r.Servings == servings ? r.UpdatedAt : now)
                    .SetProperty(r => r.Servings, servings),
                cancellationToken);
        return matched > 0;
    }

    /// <summary>The servings the user wants and the base servings of every recipe on the user's list.</summary>
    public async Task<IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)>> ListRecipeServingsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.ShoppingListRecipes
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .Join(db.Recipes, r => r.RecipeId, rc => rc.Id, (r, rc) => new { r.RecipeId, r.Servings, rc.BaseServings })
            .ToListAsync(cancellationToken);
        return rows.Select(r => (r.RecipeId, r.Servings, r.BaseServings)).ToList();
    }

    // Runs a unit in one transaction through the execution strategy (a retry repeats it whole).
    private static async Task<T> InTransactionAsync<T>(
        FridgeForkDbContext db,
        Func<CancellationToken, Task<T>> unit,
        CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var result = await unit(ct);
                await transaction.CommitAsync(ct);
                return result;
            },
            cancellationToken);
    }

    // A recipe row lives only while the user has a source line for it.
    private static Task<int> DeleteOrphanRecipesAsync(FridgeForkDbContext db, Guid userId, CancellationToken ct) =>
        db.ShoppingListRecipes
            .Where(r => r.UserId == userId
                && !db.ShoppingListItemSources.Any(s => s.UserId == userId && s.RecipeId == r.RecipeId))
            .ExecuteDeleteAsync(ct);

    private static async Task UpsertRecipeServingsAsync(
        FridgeForkDbContext db,
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        DateTime now,
        CancellationToken ct)
    {
        var recipeIds = additions.SelectMany(a => a.Lines).Select(l => l.RecipeId).Distinct().ToArray();
        if (recipeIds.Length == 0)
        {
            return;
        }

        var rows = await db.ShoppingListRecipes
            .Where(r => r.UserId == userId && recipeIds.Contains(r.RecipeId))
            .ToDictionaryAsync(r => r.RecipeId, ct);
        var bases = await db.Recipes
            .AsNoTracking()
            .Where(r => recipeIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.BaseServings, ct);

        foreach (var recipeId in recipeIds)
        {
            int? given = servingsByRecipe is not null && servingsByRecipe.TryGetValue(recipeId, out var g) ? g : null;
            if (rows.TryGetValue(recipeId, out var row))
            {
                if (given is { } value && row.Servings != value)
                {
                    row.Servings = value;
                    row.UpdatedAt = now;
                }

                continue;
            }

            db.ShoppingListRecipes.Add(new ShoppingListRecipe
            {
                UserId = userId,
                RecipeId = recipeId,
                Servings = given ?? (bases.TryGetValue(recipeId, out var b) ? b : 1),
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    // One attempt of AddAsync. The execution strategy may call it again after a transient failure, so it starts from
    // a clean change tracker and opens (and, on any exit but the commit, rolls back) its own transaction.
    private static async Task<AddShoppingListOutcome> AddOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        int limit,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // First statement: lock and read the user's items. Nothing below runs for this user until we commit.
        var existing = await db.Database
            .SqlQuery<ExistingItem>(
                $"SELECT ProductId, IsManual, IsChecked, FridgeUnit FROM ShoppingListItems WITH (UPDLOCK, HOLDLOCK) WHERE UserId = {userId}")
            .ToListAsync(cancellationToken);
        var existingById = existing.ToDictionary(e => e.ProductId);

        var newCount = additions.Count(a => !existingById.ContainsKey(a.ProductId));
        if (newCount > 0 && existing.Count + newCount > limit)
        {
            // Nothing was written; leaving the scope rolls the (read-only) transaction back and frees the lock.
            return new AddShoppingListOutcome(LimitReached: true, Added: 0, Updated: 0, Unchanged: 0, TotalCount: existing.Count);
        }

        // The recipes each existing item already has a source for: a recipe's lines are copied once, never refreshed.
        var haveSource = new HashSet<(Guid ProductId, Guid RecipeId)>();
        var existingWithLines = additions
            .Where(a => a.Lines.Count > 0 && existingById.ContainsKey(a.ProductId))
            .Select(a => a.ProductId)
            .ToArray();
        if (existingWithLines.Length > 0)
        {
            var pairs = await db.ShoppingListItemSources
                .AsNoTracking()
                .Where(s => s.UserId == userId && existingWithLines.Contains(s.ProductId))
                .Select(s => new { s.ProductId, s.RecipeId })
                .Distinct()
                .ToListAsync(cancellationToken);
            haveSource.UnionWith(pairs.Select(p => (p.ProductId, p.RecipeId)));
        }

        int added = 0, updated = 0, unchanged = 0;
        var gainedSources = new List<Guid>();
        var becameManual = new List<Guid>();
        var setSnapshot = new List<(Guid ProductId, Quantity Quantity)>();

        foreach (var addition in additions)
        {
            if (!existingById.TryGetValue(addition.ProductId, out var item))
            {
                db.ShoppingListItems.Add(new ShoppingListItem
                {
                    UserId = userId,
                    ProductId = addition.ProductId,
                    IsManual = addition.IsManual,
                    IsChecked = false,
                    AddedAt = now,
                    UpdatedAt = now,
                    FridgeQuantity = CopyOf(addition.FridgeQuantity),
                    Sources = [.. addition.Lines.Select(line => ToSource(userId, addition.ProductId, line))],
                });
                added++;
                continue;
            }

            var newLines = addition.Lines.Where(line => !haveSource.Contains((addition.ProductId, line.RecipeId))).ToList();
            db.ShoppingListItemSources.AddRange(newLines.Select(line => ToSource(userId, addition.ProductId, line)));

            // A snapshot is stored once (never overwritten), and only when this add brings a new recipe source.
            if (addition.FridgeQuantity is { } fridge && newLines.Count > 0 && item.FridgeUnit is null)
            {
                setSnapshot.Add((addition.ProductId, fridge));
            }

            var manualFlips = addition.IsManual && !item.IsManual;
            if (manualFlips)
            {
                becameManual.Add(addition.ProductId);
                updated++;
            }
            else if (newLines.Count > 0)
            {
                gainedSources.Add(addition.ProductId);
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await UpsertRecipeServingsAsync(db, userId, additions, servingsByRecipe, now, cancellationToken);

        // Changed items have something new to buy: un-check them. The two groups are disjoint, so each row is written once.
        if (gainedSources.Count > 0)
        {
            var ids = gainedSources.ToArray();
            await db.ShoppingListItems
                .Where(i => i.UserId == userId && ids.Contains(i.ProductId))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(i => i.IsChecked, false).SetProperty(i => i.UpdatedAt, now),
                    cancellationToken);
        }

        if (becameManual.Count > 0)
        {
            var ids = becameManual.ToArray();
            await db.ShoppingListItems
                .Where(i => i.UserId == userId && ids.Contains(i.ProductId))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(i => i.IsManual, true).SetProperty(i => i.IsChecked, false).SetProperty(i => i.UpdatedAt, now),
                    cancellationToken);
        }

        // Snapshot only where none is stored (the SELECT above held the lock, so nothing changed meanwhile).
        foreach (var (productId, fridge) in setSnapshot)
        {
            var amount = fridge.Amount;
            var amountMax = fridge.AmountMax;
            var unit = fridge.Unit;
            await db.ShoppingListItems
                .Where(i => i.UserId == userId && i.ProductId == productId && i.FridgeQuantity == null)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(i => i.FridgeQuantity, new Quantity(amount, amountMax, unit)),
                    cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new AddShoppingListOutcome(LimitReached: false, added, updated, unchanged, TotalCount: existing.Count + added);
    }

    private static Quantity? CopyOf(Quantity? q) => q is null ? null : new Quantity(q.Amount, q.AmountMax, q.Unit);

    // A fresh Quantity per row: EF Core does not allow one complex-type instance to be shared by two tracked entities.
    private static ShoppingListItemSource ToSource(Guid userId, Guid productId, ShoppingListSourceLine line) =>
        new()
        {
            UserId = userId,
            ProductId = productId,
            RecipeId = line.RecipeId,
            Position = line.Position,
            Quantity = new Quantity(line.Quantity.Amount, line.Quantity.AmountMax, line.Quantity.Unit),
        };

    // The caller guarantees distinct products and distinct lines; a duplicate would be a primary-key violation, so
    // reject it up front as the programming error it is.
    private static void EnsureDistinct(IReadOnlyList<ShoppingListAddition> additions)
    {
        var products = new HashSet<Guid>();
        foreach (var addition in additions)
        {
            if (!products.Add(addition.ProductId))
            {
                throw new ArgumentException($"Product {addition.ProductId} is added twice in one call.", nameof(additions));
            }

            var lines = new HashSet<(Guid, int)>();
            if (addition.Lines.Any(line => !lines.Add((line.RecipeId, line.Position))))
            {
                throw new ArgumentException($"Product {addition.ProductId} has a duplicate (recipe, position) line.", nameof(additions));
            }
        }
    }

    // A foreign-key violation means the user, a product or a recipe no longer exists; the constraint name tells which.
    private static EntityNotFoundException ForeignKeyNotFound(Exception ex, IReadOnlyList<ShoppingListAddition> additions)
    {
        var message = (ex.InnerException ?? ex).Message;
        if (message.Contains("_AspNetUsers_", StringComparison.Ordinal))
        {
            return new EntityNotFoundException("User", "current");
        }

        if (message.Contains("_Recipes_", StringComparison.Ordinal))
        {
            var recipes = additions.SelectMany(a => a.Lines).Select(l => l.RecipeId).Distinct().ToList();
            return new EntityNotFoundException("Recipe", recipes.Count == 1 ? recipes[0].ToString() : "unknown");
        }

        return new EntityNotFoundException("Product", additions.Count == 1 ? additions[0].ProductId.ToString() : "unknown");
    }

    // The columns the locking read returns (an unmapped result type for Database.SqlQuery).
    private sealed record ExistingItem(Guid ProductId, bool IsManual, bool IsChecked, string? FridgeUnit);
}
