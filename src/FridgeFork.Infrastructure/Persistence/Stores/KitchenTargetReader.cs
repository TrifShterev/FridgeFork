using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Id-only reads of what a user may put into menus, cookbooks and the plan.</summary>
public sealed class KitchenTargetReader(DbContextOptions<FridgeForkDbContext> options) : IKitchenTargetReader
{
    public async Task<KitchenTargets> ReadAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var saved = await db.SavedRecipes.AsNoTracking()
            .Where(s => s.UserId == userId && s.HiddenAt == null).Select(s => s.RecipeId).ToListAsync(cancellationToken);
        var authored = await db.Recipes.AsNoTracking()
            .Where(r => r.Origin == Origin.User && r.AuthorId == userId && r.DeletedAt == null).Select(r => r.Id).ToListAsync(cancellationToken);
        var menus = await db.SavedMenus.AsNoTracking()
            .Where(m => m.UserId == userId && m.HiddenAt == null).Select(m => m.MenuId).ToListAsync(cancellationToken);
        var kitchen = await db.KitchenMenus.AsNoTracking()
            .Where(m => m.UserId == userId && m.HiddenAt == null).Select(m => m.Id).ToListAsync(cancellationToken);
        return new KitchenTargets(saved.ToHashSet(), authored.ToHashSet(), menus.ToHashSet(), kitchen.ToHashSet());
    }
}
