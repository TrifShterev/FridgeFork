using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Shared fridge-row rules. The <b>active fridge</b> of a user is the visible (not hidden) fridge flagged
/// <c>IsActive</c>, or else the main fridge. At most one fridge per user is flagged (filtered unique index).
/// </summary>
internal static class FridgeRows
{
    /// <summary>
    /// The id of the user's active fridge, or no row when the user has no fridge yet. A read: it writes nothing.
    /// Compose it into a larger query or finish it with <see cref="ActiveFridgeIdAsync"/>.
    /// </summary>
    public static IQueryable<Guid> ActiveFridgeIdQuery(FridgeForkDbContext db, Guid userId) =>
        db.Fridges
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.HiddenAt == null)
            .OrderByDescending(f => f.IsActive)
            .ThenByDescending(f => f.IsMain)
            .Select(f => f.Id)
            .Take(1);

    /// <summary>The active fridge id, or null when the user has no fridge (nothing is created).</summary>
    public static async Task<Guid?> ActiveFridgeIdAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var ids = await ActiveFridgeIdQuery(db, userId).ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : ids[0];
    }

    /// <summary>
    /// The active fridge id, creating the user's main fridge (active) when the user has none. <b>Call it under the
    /// per-user lock</b> (<see cref="UserFridgeStore.LockUserAsync"/>), inside the caller's transaction.
    /// </summary>
    public static async Task<Guid> EnsureActiveAsync(FridgeForkDbContext db, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        if (await ActiveFridgeIdAsync(db, userId, cancellationToken) is { } id)
        {
            return id;
        }

        var main = new Fridge
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = null,
            IsMain = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Fridges.Add(main);
        await db.SaveChangesAsync(cancellationToken);
        return main.Id;
    }
}
