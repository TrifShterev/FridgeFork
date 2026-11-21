using FridgeFork.Application.Abstractions.Comments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Public comment counts: not deleted, not hidden, replies included, recipe not soft-deleted.</summary>
public sealed class RecipeCommentCountReader(FridgeForkDbContext db) : IRecipeCommentCountReader
{
    public async Task<IReadOnlyDictionary<Guid, int>> GetAllCountsAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Comments
            .AsNoTracking()
            .Where(c => c.DeletedAt == null && c.HiddenAt == null)
            .Where(c => db.Recipes.Any(r => r.Id == c.RecipeId && r.DeletedAt == null))
            .GroupBy(c => c.RecipeId)
            .Select(g => new { RecipeId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.RecipeId, r => r.Count);
    }

    public Task<int> GetCountAsync(Guid recipeId, CancellationToken cancellationToken) =>
        db.Comments
            .AsNoTracking()
            .Where(c => c.RecipeId == recipeId && c.DeletedAt == null && c.HiddenAt == null)
            .Where(c => db.Recipes.Any(r => r.Id == c.RecipeId && r.DeletedAt == null))
            .CountAsync(cancellationToken);
}
