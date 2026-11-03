using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Loading;

/// <summary>
/// An explicit operator decision (<c>import-ids --cuisine</c>): sets the cuisine of already loaded catalogue recipes.
/// Unlike the loader's AI suggestion it also applies to recipes whose classification an admin Confirmed, and it keeps
/// their <c>ClassificationStatus</c>. Soft-deleted recipes are left alone. Idempotent: rows that already match are not touched.
/// </summary>
public static class CuisineOverride
{
    /// <summary>Returns how many recipes changed.</summary>
    public static async Task<int> ApplyAsync(FridgeForkDbContext db, IReadOnlyCollection<string> externalIds, string storedCuisine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(externalIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(storedCuisine);

        var recipes = await db.Recipes
            .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && externalIds.Contains(r.ExternalId) && r.DeletedAt == null && r.Cuisine != storedCuisine)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var recipe in recipes)
        {
            recipe.Cuisine = storedCuisine;
            recipe.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return recipes.Count;
    }
}
