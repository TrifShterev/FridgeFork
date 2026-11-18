using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The user's custom menus. Every statement is scoped to the owner, runs on a private context through the execution
/// strategy, and the cap count runs under the user lock. Hidden rows are never listed, read or counted.
/// </summary>
public sealed class KitchenMenuStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IKitchenMenuStore
{
    public async Task<KitchenWriteOutcome> CreateAsync(Guid userId, KitchenMenuWrite menu, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    await UserFridgeStore.LockUserAsync(db, userId, ct);
                    if (limit is { } cap)
                    {
                        var visible = await db.KitchenMenus.AsNoTracking().CountAsync(m => m.UserId == userId && m.HiddenAt == null, ct);
                        if (visible >= cap)
                        {
                            return KitchenWriteOutcome.LimitReached;
                        }
                    }

                    db.KitchenMenus.Add(new KitchenMenu
                    {
                        Id = menu.Id,
                        UserId = userId,
                        Name = menu.Name,
                        CreatedAt = now,
                        UpdatedAt = now,
                        Items = ToItems(menu),
                    });
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return KitchenWriteOutcome.Created;
                },
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) == SqlErrors.ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex);
        }
    }

    public async Task<KitchenWriteOutcome> UpdateAsync(Guid userId, KitchenMenuWrite menu, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    await UserFridgeStore.LockUserAsync(db, userId, ct);
                    var updated = await db.KitchenMenus
                        .Where(m => m.Id == menu.Id && m.UserId == userId && m.HiddenAt == null)
                        .ExecuteUpdateAsync(set => set.SetProperty(m => m.Name, menu.Name).SetProperty(m => m.UpdatedAt, now), ct);
                    if (updated == 0)
                    {
                        return KitchenWriteOutcome.NotFound;
                    }

                    await db.KitchenMenuItems.Where(i => i.KitchenMenuId == menu.Id).ExecuteDeleteAsync(ct);
                    db.KitchenMenuItems.AddRange(ToItems(menu));
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return KitchenWriteOutcome.Updated;
                },
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) == SqlErrors.ForeignKeyViolation)
        {
            throw ForeignKeyNotFound(ex);
        }
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid menuId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var owned = await db.KitchenMenus.AnyAsync(m => m.Id == menuId && m.UserId == userId, ct);
                if (!owned)
                {
                    return false;
                }

                await KitchenDependents.DeleteForKitchenMenuAsync(db, menuId, ct);
                var removed = await db.KitchenMenus.Where(m => m.Id == menuId && m.UserId == userId).ExecuteDeleteAsync(ct);
                await tx.CommitAsync(ct);
                return removed > 0;
            },
            cancellationToken);
    }

    public async Task<KitchenMenuRecord?> GetAsync(Guid userId, Guid menuId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.KitchenMenus.AsNoTracking()
            .Where(m => m.Id == menuId && m.UserId == userId && m.HiddenAt == null)
            .Select(m => new { m.Id, m.Name, m.CreatedAt, m.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var items = await db.KitchenMenuItems.AsNoTracking()
            .Where(i => i.KitchenMenuId == menuId)
            .OrderBy(i => i.Position)
            .Select(i => new KitchenMenuItemRecord(i.Position, i.RecipeId, i.Course))
            .ToListAsync(cancellationToken);
        return new KitchenMenuRecord(row.Id, row.Name, row.CreatedAt, row.UpdatedAt, items);
    }

    public async Task<KitchenMenuList> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.KitchenMenus.AsNoTracking()
            .Where(m => m.UserId == userId && m.HiddenAt == null)
            .OrderByDescending(m => m.CreatedAt)
            .ThenBy(m => m.Id)
            .Select(m => new
            {
                m.Id,
                m.Name,
                m.CreatedAt,
                m.UpdatedAt,
                Items = m.Items.OrderBy(i => i.Position).Select(i => new KitchenMenuItemRecord(i.Position, i.RecipeId, i.Course)).ToList(),
            })
            .ToListAsync(cancellationToken);
        var hidden = await db.KitchenMenus.AsNoTracking().CountAsync(m => m.UserId == userId && m.HiddenAt != null, cancellationToken);
        return new KitchenMenuList(
            rows.Select(r => new KitchenMenuRecord(r.Id, r.Name, r.CreatedAt, r.UpdatedAt, r.Items)).ToList(),
            hidden);
    }

    private static List<KitchenMenuItem> ToItems(KitchenMenuWrite menu) =>
        menu.Items.Select((item, index) => new KitchenMenuItem
        {
            KitchenMenuId = menu.Id,
            Position = index,
            RecipeId = item.RecipeId,
            Course = item.Course,
        }).ToList();

    private static EntityNotFoundException ForeignKeyNotFound(Exception ex)
    {
        var message = (ex.InnerException ?? ex).Message;
        return message.Contains("AspNetUsers", StringComparison.Ordinal)
            ? new EntityNotFoundException("User", "current")
            : new EntityNotFoundException("Recipe", "unknown");
    }
}
