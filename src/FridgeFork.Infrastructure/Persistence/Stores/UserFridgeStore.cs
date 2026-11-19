using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// A signed-in user's fridge. Every statement is scoped to the owner's id and commits on its own, on a private
/// context. <c>AddAsync</c> runs in one transaction whose first statement reads the user's items with
/// <c>UPDLOCK, HOLDLOCK</c> (a range lock that also serialises a user with no rows yet), through the execution
/// strategy so a transient retry repeats the whole unit. It only inserts or fills in; nothing it does deletes or
/// lowers a value. All values are SQL parameters.
/// </summary>
public sealed class UserFridgeStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IUserFridgeStore
{
    public async Task<IReadOnlyList<FridgeItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (await FridgeRows.ActiveFridgeIdAsync(db, userId, cancellationToken) is not { } fridgeId)
        {
            return [];
        }

        var rows = await db.UserFridgeItems
            .AsNoTracking()
            .Where(i => i.FridgeId == fridgeId)
            .OrderBy(i => i.AddedAt)
            .ThenBy(i => i.ProductId)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(i => new FridgeItemRecord(i.ProductId, i.Quantity, i.ExpiresOn, i.Source, i.AddedAt, i.UpdatedAt))];
    }

    public async Task<AddFridgeOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        FridgeMergeMode mode,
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
            var activeId = await FridgeRows.ActiveFridgeIdAsync(db, userId, cancellationToken);
            var total = activeId is { } id
                ? await db.UserFridgeItems.AsNoTracking().CountAsync(i => i.FridgeId == id, cancellationToken)
                : 0;
            return new AddFridgeOutcome(false, 0, 0, 0, total);
        }

        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                ct => AddOnceAsync(db, userId, additions, limit, mode, now, ct),
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            var message = (ex.InnerException ?? ex).Message;
            throw message.Contains("_AspNetUsers_", StringComparison.Ordinal)
                ? new EntityNotFoundException("User", "current")
                : new EntityNotFoundException("Product", additions.Count == 1 ? additions[0].ProductId.ToString() : "unknown");
        }
    }

    public async Task<bool> UpdateAsync(Guid userId, Guid productId, FridgeItemPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);

        if (await FridgeRows.ActiveFridgeIdAsync(db, userId, cancellationToken) is not { } fridgeId)
        {
            return false;
        }

        var item = await db.UserFridgeItems.FirstOrDefaultAsync(i => i.FridgeId == fridgeId && i.ProductId == productId, cancellationToken);
        if (item is null)
        {
            return false;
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
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public async Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (await FridgeRows.ActiveFridgeIdAsync(db, userId, cancellationToken) is not { } fridgeId)
        {
            return false;
        }

        return await db.UserFridgeItems
            .Where(i => i.FridgeId == fridgeId && i.ProductId == productId)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (await FridgeRows.ActiveFridgeIdAsync(db, userId, cancellationToken) is not { } fridgeId)
        {
            return 0;
        }

        return await db.UserFridgeItems.Where(i => i.FridgeId == fridgeId).ExecuteDeleteAsync(cancellationToken);
    }

    // One attempt of AddAsync: a clean change tracker and its own transaction on each call.
    private static async Task<AddFridgeOutcome> AddOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        FridgeMergeMode mode,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockUserAsync(db, userId, cancellationToken);
        var fridgeId = await FridgeRows.EnsureActiveAsync(db, userId, now, cancellationToken);
        var outcome = await ApplyAdditionsAsync(db, fridgeId, additions, limit, mode, now, cancellationToken);
        if (!outcome.LimitReached)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return outcome;
    }

    /// <summary>
    /// The first statement of every per-user critical section (fridge add, scan reserve, poor-photo complete, scan confirm):
    /// a key-range lock on the user's <c>AspNetUsers</c> row, held to the end of the transaction. All callers take it before
    /// any other lock, so they queue behind each other rather than deadlocking, and it works for a user with no rows yet.
    /// </summary>
    internal static Task LockUserAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Database
            .SqlQuery<int>($"SELECT 1 AS [Value] FROM AspNetUsers WITH (UPDLOCK, HOLDLOCK) WHERE Id = {userId}")
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The merge itself, inside a transaction the caller has begun and commits (shared with the scan confirm so both follow
    /// exactly the same rules, lock and cap). Writes nothing when <c>LimitReached</c> is true.
    /// </summary>
    internal static async Task<AddFridgeOutcome> ApplyAdditionsAsync(
        FridgeForkDbContext db,
        Guid fridgeId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        FridgeMergeMode mode,
        DateTime now,
        CancellationToken cancellationToken)
    {
        // First statement: lock and read the user's product ids.
        var existingIds = await db.Database
            .SqlQuery<Guid>($"SELECT ProductId AS [Value] FROM UserFridgeItems WITH (UPDLOCK, HOLDLOCK) WHERE FridgeId = {fridgeId}")
            .ToListAsync(cancellationToken);
        var existing = existingIds.ToHashSet();

        var newCount = additions.Count(a => !existing.Contains(a.ProductId));
        if (newCount > 0 && existing.Count + newCount > limit)
        {
            return new AddFridgeOutcome(true, 0, 0, 0, existing.Count);
        }

        var tracked = new Dictionary<Guid, UserFridgeItem>();
        if (mode == FridgeMergeMode.Replace)
        {
            var touched = additions.Where(a => existing.Contains(a.ProductId)).Select(a => a.ProductId).ToArray();
            if (touched.Length > 0)
            {
                tracked = await db.UserFridgeItems
                    .Where(i => i.FridgeId == fridgeId && touched.Contains(i.ProductId))
                    .ToDictionaryAsync(i => i.ProductId, cancellationToken);
            }
        }

        int added = 0, updated = 0, unchanged = 0;
        foreach (var addition in additions)
        {
            if (!existing.Contains(addition.ProductId))
            {
                db.UserFridgeItems.Add(new UserFridgeItem
                {
                    FridgeId = fridgeId,
                    ProductId = addition.ProductId,
                    Quantity = addition.Quantity ?? Quantity.Unspecified,
                    ExpiresOn = addition.ExpiresOn,
                    Source = addition.Source,
                    AddedAt = now,
                    UpdatedAt = now,
                });
                added++;
                continue;
            }

            if (mode == FridgeMergeMode.KeepExisting || !tracked.TryGetValue(addition.ProductId, out var item))
            {
                unchanged++;
                continue;
            }

            var changed = false;
            if (addition.Quantity is { } quantity && quantity != item.Quantity)
            {
                item.Quantity = quantity;
                changed = true;
            }

            if (addition.ExpiresOn is { } expiresOn && expiresOn != item.ExpiresOn)
            {
                item.ExpiresOn = expiresOn;
                changed = true;
            }

            if (changed)
            {
                item.UpdatedAt = now;
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new AddFridgeOutcome(false, added, updated, unchanged, existing.Count + added);
    }
}
