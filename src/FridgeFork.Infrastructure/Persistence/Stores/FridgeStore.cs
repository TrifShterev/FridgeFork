using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The fridges themselves (see <see cref="IFridgeStore"/>). Every write is one transaction on a private context, run
/// through the execution strategy, whose first statement is the per-user lock; the limit and name checks run under it.
/// </summary>
public sealed class FridgeStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IFridgeStore
{
    public async Task<FridgeOverview> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);

        // The common case only reads; the lock and the write happen once, for a user without a main fridge.
        if (!await db.Fridges.AsNoTracking().AnyAsync(f => f.UserId == userId && f.IsMain, cancellationToken))
        {
            var now = time.GetUtcNow().UtcDateTime;
            await RunAsync(db, userId, async ct =>
            {
                await FridgeRows.EnsureActiveAsync(db, userId, now, ct);
                return FridgeWriteOutcome.Done;
            }, cancellationToken);
            db.ChangeTracker.Clear();
        }

        var rows = await db.Fridges
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.HiddenAt == null)
            .OrderByDescending(f => f.IsMain)
            .ThenBy(f => f.CreatedAt)
            .ThenBy(f => f.Id)
            .Select(f => new { f.Id, f.Name, f.IsMain, f.IsActive, f.CreatedAt, ItemCount = f.Items.Count() })
            .ToListAsync(cancellationToken);
        var hidden = await db.Fridges.AsNoTracking().CountAsync(f => f.UserId == userId && f.HiddenAt != null, cancellationToken);

        // Exactly one active: the flagged visible fridge, else the main one (the first row).
        var activeId = (rows.FirstOrDefault(r => r.IsActive) ?? rows[0]).Id;
        return new FridgeOverview(
            [.. rows.Select(r => new FridgeRecord(r.Id, r.Name, r.IsMain, r.Id == activeId, r.ItemCount, r.CreatedAt))],
            hidden);
    }

    public async Task<FridgeWriteOutcome> CreateCopyAsync(Guid userId, Guid newId, string name, int? limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        return await RunAsync(db, userId, async ct =>
        {
            var activeId = await FridgeRows.EnsureActiveAsync(db, userId, now, ct);

            var visibleExtra = db.Fridges.AsNoTracking().Where(f => f.UserId == userId && !f.IsMain && f.HiddenAt == null);
            if (limit is { } cap && await visibleExtra.CountAsync(ct) >= cap)
            {
                return FridgeWriteOutcome.LimitReached;
            }

            if (await visibleExtra.AnyAsync(f => f.Name == name, ct))
            {
                return FridgeWriteOutcome.NameTaken;
            }

            var source = await db.UserFridgeItems.AsNoTracking().Where(i => i.FridgeId == activeId).ToListAsync(ct);
            var fridge = new Fridge
            {
                Id = newId,
                UserId = userId,
                Name = name,
                IsMain = false,
                IsActive = false,
                CreatedAt = now,
                UpdatedAt = now,
            };
            foreach (var item in source)
            {
                fridge.Items.Add(new UserFridgeItem
                {
                    FridgeId = newId,
                    ProductId = item.ProductId,
                    Quantity = item.Quantity,
                    ExpiresOn = item.ExpiresOn,
                    Source = item.Source,
                    AddedAt = item.AddedAt,
                    UpdatedAt = now,
                });
            }

            db.Fridges.Add(fridge);
            await db.SaveChangesAsync(ct);
            return FridgeWriteOutcome.Done;
        }, cancellationToken);
    }

    public async Task<FridgeWriteOutcome> RenameAsync(Guid userId, Guid fridgeId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        return await RunAsync(db, userId, async ct =>
        {
            await FridgeRows.EnsureActiveAsync(db, userId, now, ct);
            var fridge = await db.Fridges.FirstOrDefaultAsync(f => f.Id == fridgeId && f.UserId == userId && f.HiddenAt == null, ct);
            if (fridge is null)
            {
                return FridgeWriteOutcome.NotFound;
            }

            if (fridge.IsMain)
            {
                return FridgeWriteOutcome.MainFridge;
            }

            if (await db.Fridges.AsNoTracking().AnyAsync(
                    f => f.UserId == userId && !f.IsMain && f.HiddenAt == null && f.Id != fridgeId && f.Name == name, ct))
            {
                return FridgeWriteOutcome.NameTaken;
            }

            if (!string.Equals(fridge.Name, name, StringComparison.Ordinal))
            {
                fridge.Name = name;
                fridge.UpdatedAt = now;
                await db.SaveChangesAsync(ct);
            }

            return FridgeWriteOutcome.Done;
        }, cancellationToken);
    }

    public async Task<FridgeWriteOutcome> DeleteAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        return await RunAsync(db, userId, async ct =>
        {
            await FridgeRows.EnsureActiveAsync(db, userId, now, ct);
            var fridge = await db.Fridges.AsNoTracking()
                .Where(f => f.Id == fridgeId && f.UserId == userId && f.HiddenAt == null)
                .Select(f => new { f.IsMain, f.IsActive })
                .FirstOrDefaultAsync(ct);
            if (fridge is null)
            {
                return FridgeWriteOutcome.NotFound;
            }

            if (fridge.IsMain)
            {
                return FridgeWriteOutcome.MainFridge;
            }

            // The items go with it (cascade). Delete first, then flag the main fridge: one flagged row at a time.
            await db.Fridges.Where(f => f.Id == fridgeId && f.UserId == userId).ExecuteDeleteAsync(ct);
            if (fridge.IsActive)
            {
                await db.Fridges.Where(f => f.UserId == userId && f.IsMain)
                    .ExecuteUpdateAsync(set => set.SetProperty(f => f.IsActive, true), ct);
            }

            return FridgeWriteOutcome.Done;
        }, cancellationToken);
    }

    public async Task<FridgeWriteOutcome> ActivateAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        return await RunAsync(db, userId, async ct =>
        {
            await FridgeRows.EnsureActiveAsync(db, userId, now, ct);
            var target = await db.Fridges.AsNoTracking()
                .Where(f => f.Id == fridgeId && f.UserId == userId && f.HiddenAt == null)
                .Select(f => new { f.IsActive })
                .FirstOrDefaultAsync(ct);
            if (target is null)
            {
                return FridgeWriteOutcome.NotFound;
            }

            // Clear the others first (the filtered unique index allows one flagged row), then flag the target.
            await db.Fridges.Where(f => f.UserId == userId && f.IsActive && f.Id != fridgeId)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.IsActive, false), ct);
            if (!target.IsActive)
            {
                await db.Fridges.Where(f => f.Id == fridgeId && f.UserId == userId)
                    .ExecuteUpdateAsync(set => set.SetProperty(f => f.IsActive, true), ct);
            }

            return FridgeWriteOutcome.Done;
        }, cancellationToken);
    }

    // One unit of work: transaction, the user lock first, then the body. Non-Done outcomes write nothing beyond the
    // lazily created main fridge, so the transaction always commits.
    private static async Task<FridgeWriteOutcome> RunAsync(
        FridgeForkDbContext db,
        Guid userId,
        Func<CancellationToken, Task<FridgeWriteOutcome>> body,
        CancellationToken cancellationToken)
    {
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    await UserFridgeStore.LockUserAsync(db, userId, ct);
                    var outcome = await body(ct);
                    await tx.CommitAsync(ct);
                    return outcome;
                },
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            throw new EntityNotFoundException("User", "current");
        }
    }
}
