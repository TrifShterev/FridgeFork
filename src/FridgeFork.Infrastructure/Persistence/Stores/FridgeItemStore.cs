using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The items of one named fridge of a user (for a company admin). Every statement is scoped to
/// <c>Fridge.Id == fridgeId &amp;&amp; UserId == userId &amp;&amp; HiddenAt == null</c>; no method creates a fridge or changes
/// one. Writes run in one transaction that first takes the per-user lock (<see cref="UserFridgeStore.LockUserAsync"/>),
/// then checks the scope under it, through the execution strategy. Item merge rules are those of
/// <see cref="UserFridgeStore"/> in Replace mode (shared code).
/// </summary>
public sealed class FridgeItemStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IFridgeItemStore
{
    public async Task<IReadOnlyList<FridgeItemRecord>?> ListAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (!await InScopeAsync(db, userId, fridgeId, cancellationToken))
        {
            return null;
        }

        var rows = await db.UserFridgeItems
            .AsNoTracking()
            .Where(i => i.FridgeId == fridgeId)
            .OrderBy(i => i.AddedAt)
            .ThenBy(i => i.ProductId)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(i => new FridgeItemRecord(i.ProductId, i.Quantity, i.ExpiresOn, i.Source, i.AddedAt, i.UpdatedAt))];
    }

    public async Task<AddFridgeOutcome?> AddAsync(
        Guid userId,
        Guid fridgeId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(additions);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var products = new HashSet<Guid>();
        if (additions.Any(a => !products.Add(a.ProductId)))
        {
            throw new ArgumentException("A product is added twice in one call.", nameof(additions));
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        if (additions.Count == 0)
        {
            if (!await InScopeAsync(db, userId, fridgeId, cancellationToken))
            {
                return null;
            }

            var total = await db.UserFridgeItems.AsNoTracking().CountAsync(i => i.FridgeId == fridgeId, cancellationToken);
            return new AddFridgeOutcome(false, 0, 0, 0, total);
        }

        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    await UserFridgeStore.LockUserAsync(db, userId, ct);
                    if (!await InScopeAsync(db, userId, fridgeId, ct))
                    {
                        return (AddFridgeOutcome?)null;
                    }

                    var outcome = await UserFridgeStore.ApplyAdditionsAsync(db, fridgeId, additions, limit, FridgeMergeMode.Replace, now, ct);
                    if (!outcome.LimitReached)
                    {
                        await transaction.CommitAsync(ct);
                    }

                    return outcome;
                },
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            var message = (ex.InnerException ?? ex).Message;
            throw message.Contains("_AspNetUsers_", StringComparison.Ordinal)
                ? new EntityNotFoundException("User", userId.ToString())
                : new EntityNotFoundException("Product", additions.Count == 1 ? additions[0].ProductId.ToString() : "unknown");
        }
    }

    public async Task<FridgeItemWriteOutcome> UpdateAsync(
        Guid userId,
        Guid fridgeId,
        Guid productId,
        FridgeItemPatch patch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        return await InLockedScopeAsync(
            db,
            userId,
            fridgeId,
            async ct =>
            {
                var item = await db.UserFridgeItems.FirstOrDefaultAsync(i => i.FridgeId == fridgeId && i.ProductId == productId, ct);
                if (item is null)
                {
                    return FridgeItemWriteOutcome.ItemNotFound;
                }

                var changed = false;
                if (patch.Quantity is { } quantity && quantity != item.Quantity)
                {
                    item.Quantity = quantity;
                    changed = true;
                }

                if (patch.SetExpiresOn && patch.ExpiresOn != item.ExpiresOn)
                {
                    item.ExpiresOn = patch.ExpiresOn;
                    changed = true;
                }

                if (changed)
                {
                    item.UpdatedAt = now;
                    await db.SaveChangesAsync(ct);
                }

                return FridgeItemWriteOutcome.Done;
            },
            cancellationToken);
    }

    public async Task<FridgeItemWriteOutcome> RemoveAsync(Guid userId, Guid fridgeId, Guid productId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await InLockedScopeAsync(
            db,
            userId,
            fridgeId,
            async ct => await db.UserFridgeItems
                .Where(i => i.FridgeId == fridgeId && i.ProductId == productId)
                .ExecuteDeleteAsync(ct) > 0
                ? FridgeItemWriteOutcome.Done
                : FridgeItemWriteOutcome.ItemNotFound,
            cancellationToken);
    }

    // One transaction: per-user lock first, then the fridge scope under the lock, then the body; commits on success.
    private static Task<FridgeItemWriteOutcome> InLockedScopeAsync(
        FridgeForkDbContext db,
        Guid userId,
        Guid fridgeId,
        Func<CancellationToken, Task<FridgeItemWriteOutcome>> body,
        CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await UserFridgeStore.LockUserAsync(db, userId, ct);
                if (!await InScopeAsync(db, userId, fridgeId, ct))
                {
                    return FridgeItemWriteOutcome.FridgeNotFound;
                }

                var outcome = await body(ct);
                await transaction.CommitAsync(ct);
                return outcome;
            },
            cancellationToken);
    }

    private static Task<bool> InScopeAsync(FridgeForkDbContext db, Guid userId, Guid fridgeId, CancellationToken cancellationToken) =>
        db.Fridges.AsNoTracking().AnyAsync(f => f.Id == fridgeId && f.UserId == userId && f.HiddenAt == null, cancellationToken);
}
