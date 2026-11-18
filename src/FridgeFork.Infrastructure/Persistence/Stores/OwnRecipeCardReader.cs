using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Card data of the caller's own approved recipes (Origin User, Public or Private, not deleted): one no-tracking projection,
/// with the titles and the required-product count in the same statement. Another author's, pending, rejected or deleted ids
/// are left out.
/// </summary>
public sealed class OwnRecipeCardReader(FridgeForkDbContext db) : IOwnRecipeCardReader
{
    public async Task<IReadOnlyList<OwnRecipeCard>> GetApprovedAsync(
        Guid authorId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var ids = recipeIds.Distinct().ToList();
        var rows = await db.Recipes
            .AsNoTracking()
            .Where(r => ids.Contains(r.Id)
                && r.Origin == Origin.User
                && r.AuthorId == authorId
                && r.DeletedAt == null
                && (r.Visibility == Visibility.Public || r.Visibility == Visibility.Private))
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Minutes,
                r.Difficulty,
                r.BaseServings,
                r.ImageKey,
                RequiredCount = r.Ingredients.Where(i => !i.IsOptional).Select(i => i.ProductId).Distinct().Count(),
                Titles = r.Translations.Select(t => new { t.Lang, t.Title, t.Status }).ToList(),
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(r => new OwnRecipeCard(
                r.Id,
                r.Slug,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Minutes,
                r.Difficulty,
                r.BaseServings,
                r.ImageKey,
                r.RequiredCount,
                [.. r.Titles.OrderBy(t => t.Lang).Select(t => new OwnRecipeTitle(t.Lang, t.Title, t.Status))])),
        ];
    }

    public async Task<IReadOnlyList<OwnRecipeIngredients>> GetIngredientsAsync(
        Guid authorId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var ids = recipeIds.Distinct().ToList();
        var recipes = await db.Recipes
            .AsNoTracking()
            .Where(r => ids.Contains(r.Id)
                && r.Origin == Origin.User
                && r.AuthorId == authorId
                && r.DeletedAt == null
                && (r.Visibility == Visibility.Public || r.Visibility == Visibility.Private))
            .Select(r => new { r.Id, r.BaseServings })
            .ToListAsync(cancellationToken);
        if (recipes.Count == 0)
        {
            return [];
        }

        var found = recipes.Select(r => r.Id).ToList();
        var lines = await db.RecipeIngredients
            .AsNoTracking()
            .Where(i => found.Contains(i.RecipeId))
            .OrderBy(i => i.Position)
            .Select(i => new RecipeIngredientLineRow(i.RecipeId, i.ProductId, i.Position, i.Quantity, i.IsOptional))
            .ToListAsync(cancellationToken);

        var byRecipe = lines.ToLookup(l => l.RecipeId);
        return [.. recipes.Select(r => new OwnRecipeIngredients(r.Id, r.BaseServings, [.. byRecipe[r.Id]]))];
    }
}
