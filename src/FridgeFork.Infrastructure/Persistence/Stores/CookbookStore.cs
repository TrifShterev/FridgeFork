using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>The user's cookbooks; same rules as <see cref="KitchenMenuStore"/>.</summary>
public sealed class CookbookStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : ICookbookStore
{
    public async Task<KitchenWriteOutcome> CreateAsync(Guid userId, CookbookWrite cookbook, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cookbook);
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
                        var visible = await db.Cookbooks.AsNoTracking().CountAsync(c => c.UserId == userId && c.HiddenAt == null, ct);
                        if (visible >= cap)
                        {
                            return KitchenWriteOutcome.LimitReached;
                        }
                    }

                    db.Cookbooks.Add(new Cookbook
                    {
                        Id = cookbook.Id,
                        UserId = userId,
                        Name = cookbook.Name,
                        Description = cookbook.Description,
                        CreatedAt = now,
                        UpdatedAt = now,
                        Entries = ToEntries(userId, cookbook),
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

    public async Task<KitchenWriteOutcome> UpdateAsync(Guid userId, CookbookWrite cookbook, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cookbook);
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
                    var updated = await db.Cookbooks
                        .Where(c => c.Id == cookbook.Id && c.UserId == userId && c.HiddenAt == null)
                        .ExecuteUpdateAsync(
                            set => set.SetProperty(c => c.Name, cookbook.Name)
                                .SetProperty(c => c.Description, cookbook.Description)
                                .SetProperty(c => c.UpdatedAt, now),
                            ct);
                    if (updated == 0)
                    {
                        return KitchenWriteOutcome.NotFound;
                    }

                    await db.CookbookEntries.Where(e => e.CookbookId == cookbook.Id).ExecuteDeleteAsync(ct);
                    db.CookbookEntries.AddRange(ToEntries(userId, cookbook));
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

    public async Task<bool> DeleteAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var removed = await db.Cookbooks.Where(c => c.Id == cookbookId && c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return removed > 0;
    }

    public async Task<CookbookRecord?> GetAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.Cookbooks.AsNoTracking()
            .Where(c => c.Id == cookbookId && c.UserId == userId && c.HiddenAt == null)
            .Select(c => new { c.Id, c.Name, c.Description, c.CreatedAt, c.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var entries = await db.CookbookEntries.AsNoTracking()
            .Where(e => e.CookbookId == cookbookId)
            .OrderBy(e => e.Position)
            .Select(e => new { e.Position, e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId })
            .ToListAsync(cancellationToken);
        return new CookbookRecord(
            row.Id,
            row.Name,
            row.Description,
            row.CreatedAt,
            row.UpdatedAt,
            entries.Select(e => new CookbookEntryRecord(e.Position, e.Kind, Target(e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId))).ToList());
    }

    public async Task<CookbookList> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.Cookbooks.AsNoTracking()
            .Where(c => c.UserId == userId && c.HiddenAt == null)
            .OrderByDescending(c => c.UpdatedAt)
            .ThenBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Description,
                c.CreatedAt,
                c.UpdatedAt,
                Entries = c.Entries.OrderBy(e => e.Position)
                    .Select(e => new { e.Position, e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);
        var hidden = await db.Cookbooks.AsNoTracking().CountAsync(c => c.UserId == userId && c.HiddenAt != null, cancellationToken);
        return new CookbookList(
            rows.Select(r => new CookbookRecord(
                r.Id,
                r.Name,
                r.Description,
                r.CreatedAt,
                r.UpdatedAt,
                r.Entries.Select(e => new CookbookEntryRecord(e.Position, e.Kind, Target(e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId))).ToList())).ToList(),
            hidden);
    }

    private static Guid Target(KitchenItemKind kind, Guid? recipeId, Guid? savedMenuId, Guid? kitchenMenuId) =>
        (kind switch
        {
            KitchenItemKind.Recipe => recipeId,
            KitchenItemKind.SavedMenu => savedMenuId,
            _ => kitchenMenuId,
        }) ?? Guid.Empty;

    private static List<CookbookEntry> ToEntries(Guid userId, CookbookWrite cookbook) =>
        cookbook.Entries.Select((e, index) => new CookbookEntry
        {
            CookbookId = cookbook.Id,
            Position = index,
            UserId = userId,
            Kind = e.Kind,
            RecipeId = e.Kind == KitchenItemKind.Recipe ? e.TargetId : null,
            SavedMenuId = e.Kind == KitchenItemKind.SavedMenu ? e.TargetId : null,
            KitchenMenuId = e.Kind == KitchenItemKind.KitchenMenu ? e.TargetId : null,
        }).ToList();

    private static EntityNotFoundException ForeignKeyNotFound(Exception ex)
    {
        var message = (ex.InnerException ?? ex).Message;
        return message.Contains("AspNetUsers", StringComparison.Ordinal)
            ? new EntityNotFoundException("User", "current")
            : new EntityNotFoundException("CookbookEntry", "target");
    }
}
