using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>The user's meal plan; same rules as <see cref="KitchenMenuStore"/>. Entries are never hidden.</summary>
public sealed class MealPlanStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IMealPlanStore
{
    public async Task<IReadOnlyList<MealPlanEntryRecord>> ListAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.MealPlanEntries.AsNoTracking()
            .Where(e => e.UserId == userId && e.Date >= from && e.Date <= to)
            .ToListAsync(cancellationToken);
        // Slot is stored as a string; order by the MealSlot enum value in memory (range is small).
        // Within a slot: entries with a time first (by time), entries without a time last, then Position.
        return rows
            .OrderBy(e => e.Date).ThenBy(e => e.Slot)
            .ThenBy(e => e.Time is null).ThenBy(e => e.Time).ThenBy(e => e.Position).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id)
            .Select(ToRecord)
            .ToList();
    }

    public async Task<MealPlanEntryRecord?> GetAsync(Guid userId, Guid entryId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.MealPlanEntries.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entryId && e.UserId == userId, cancellationToken);
        return row is null ? null : ToRecord(row);
    }

    public async Task<KitchenWriteOutcome> AddAsync(Guid userId, MealPlanEntryWrite entry, int maxPerDay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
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
                    var day = await db.MealPlanEntries.AsNoTracking().CountAsync(e => e.UserId == userId && e.Date == entry.Date, ct);
                    if (day >= maxPerDay)
                    {
                        return KitchenWriteOutcome.LimitReached;
                    }

                    var position = entry.Position;
                    if (position is null)
                    {
                        var max = await db.MealPlanEntries.AsNoTracking()
                            .Where(e => e.UserId == userId && e.Date == entry.Date && e.Slot == entry.Slot)
                            .MaxAsync(e => (int?)e.Position, ct);
                        position = max is null ? 0 : max + 1;
                    }

                    db.MealPlanEntries.Add(new MealPlanEntry
                    {
                        Id = entry.Id,
                        UserId = userId,
                        Date = entry.Date,
                        Slot = entry.Slot,
                        Position = position.Value,
                        Kind = entry.Kind,
                        RecipeId = entry.Kind == KitchenItemKind.Recipe ? entry.TargetId : null,
                        SavedMenuId = entry.Kind == KitchenItemKind.SavedMenu ? entry.TargetId : null,
                        KitchenMenuId = entry.Kind == KitchenItemKind.KitchenMenu ? entry.TargetId : null,
                        Servings = entry.Servings,
                        Time = entry.Time,
                        CreatedAt = now,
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

    public async Task<KitchenWriteOutcome> UpdateAsync(Guid userId, Guid entryId, MealPlanEntryChange change, int maxPerDay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await UserFridgeStore.LockUserAsync(db, userId, ct);
                var current = await db.MealPlanEntries.AsNoTracking()
                    .Where(e => e.Id == entryId && e.UserId == userId)
                    .Select(e => new { e.Date })
                    .FirstOrDefaultAsync(ct);
                if (current is null)
                {
                    return KitchenWriteOutcome.NotFound;
                }

                if (current.Date != change.Date)
                {
                    var day = await db.MealPlanEntries.AsNoTracking()
                        .CountAsync(e => e.UserId == userId && e.Date == change.Date && e.Id != entryId, ct);
                    if (day >= maxPerDay)
                    {
                        return KitchenWriteOutcome.LimitReached;
                    }
                }

                await db.MealPlanEntries
                    .Where(e => e.Id == entryId && e.UserId == userId)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(e => e.Date, change.Date)
                            .SetProperty(e => e.Slot, change.Slot)
                            .SetProperty(e => e.Position, change.Position)
                            .SetProperty(e => e.Servings, change.Servings)
                            .SetProperty(e => e.Time, change.Time),
                        ct);
                await tx.CommitAsync(ct);
                return KitchenWriteOutcome.Updated;
            },
            cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid entryId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var removed = await db.MealPlanEntries.Where(e => e.Id == entryId && e.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return removed > 0;
    }

    private static MealPlanEntryRecord ToRecord(MealPlanEntry e) => new(
        e.Id,
        e.Date,
        e.Slot,
        e.Position,
        e.Kind,
        (e.Kind switch
        {
            KitchenItemKind.Recipe => e.RecipeId,
            KitchenItemKind.SavedMenu => e.SavedMenuId,
            _ => e.KitchenMenuId,
        }) ?? Guid.Empty,
        e.Servings,
        e.CreatedAt,
        e.Time);

    private static EntityNotFoundException ForeignKeyNotFound(Exception ex)
    {
        var message = (ex.InnerException ?? ex).Message;
        return message.Contains("AspNetUsers", StringComparison.Ordinal)
            ? new EntityNotFoundException("User", "current")
            : new EntityNotFoundException("MealPlanTarget", "unknown");
    }
}
