using FridgeFork.Application.Abstractions.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Reads recipe ingredient lines with their quantities for the shopping list, at write time. One read-only,
/// parameterized query; soft-deleted recipes are skipped, no visibility rules are applied.
/// </summary>
public sealed class RecipeIngredientReader(FridgeForkDbContext db) : IRecipeIngredientReader
{
    public async Task<IReadOnlyList<RecipeIngredientLineRow>> ReadLinesAsync(
        IReadOnlyCollection<Guid> recipeIds,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        ArgumentNullException.ThrowIfNull(productIds);
        if (recipeIds.Count == 0 || productIds.Count == 0)
        {
            return [];
        }

        var recipes = recipeIds.ToArray();
        var products = productIds.ToArray();

        return await (
            from line in db.RecipeIngredients.AsNoTracking()
            join recipe in db.Recipes.AsNoTracking() on line.RecipeId equals recipe.Id
            where recipe.DeletedAt == null && recipes.Contains(line.RecipeId) && products.Contains(line.ProductId)
            orderby line.RecipeId, line.Position
            select new RecipeIngredientLineRow(line.RecipeId, line.ProductId, line.Position, line.Quantity, line.IsOptional))
            .ToListAsync(cancellationToken);
    }
}
