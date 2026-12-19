using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Loads one recipe by slug for the recipe page: the recipe row, the status of every translation, and the
/// requested language's texts (ingredients with names and notes, steps). No visibility filtering.
/// </summary>
public sealed class RecipeDetailReader(FridgeForkDbContext db) : IRecipeDetailReader
{
    public async Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(slug);

        // The slug column is unique under the database collation (case-insensitive), so this is an index seek that
        // yields at most one candidate; the ordinal comparison then makes the match exact.
        var recipe = await db.Recipes
            .AsNoTracking()
            .Where(r => r.Slug == slug && r.DeletedAt == null)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Origin,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Minutes,
                r.PrepMinutes,
                r.CookMinutes,
                r.Difficulty,
                r.BaseServings,
                r.ImageKey,
                r.ImageAttribution,
                r.ImageSourceUrl,
                r.SourceUrl,
                r.UpdatedAt,
                r.AuthorId,
                r.ContentSource,
                r.FinalWeightGrams,
                Nutrition = RecipeNutritionProjection.RowOf(db, r.Id),
                AuthorName = r.Origin == Origin.User
                    ? db.Users.Where(u => u.Id == r.AuthorId && u.DeletedAt == null).Select(u => u.DisplayName).FirstOrDefault()
                    : null,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (recipe is null || !string.Equals(recipe.Slug, slug, StringComparison.Ordinal))
        {
            return null;
        }

        var translations = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => t.RecipeId == recipe.Id)
            .Select(t => new { t.Lang, t.Title, t.Description, t.Status, t.UpdatedAt })
            .ToListAsync(cancellationToken);

        var statuses = translations.ToDictionary(t => t.Lang, t => t.Status);
        var current = translations.FirstOrDefault(t => t.Lang == language);

        RecipeDetailText? text = null;
        var updatedAt = recipe.UpdatedAt;
        if (current is not null)
        {
            text = await LoadTextAsync(recipe.Id, language, current.Title, current.Description, cancellationToken);
            if (current.UpdatedAt > updatedAt)
            {
                updatedAt = current.UpdatedAt;
            }
        }

        RecipeNutritionRecord? nutrition = null;
        if (recipe.Nutrition is { } nutritionRow)
        {
            var codes = await RecipeNutritionProjection.SourceCodesAsync(db, recipe.Id, cancellationToken);
            nutrition = RecipeNutritionProjection.ToRecord(nutritionRow, recipe.FinalWeightGrams, codes);
        }

        return new RecipeDetailRecord(
            recipe.Id,
            recipe.Slug,
            recipe.Origin,
            recipe.Visibility,
            recipe.Course,
            recipe.Cuisine,
            recipe.Minutes,
            recipe.PrepMinutes,
            recipe.CookMinutes,
            recipe.Difficulty,
            recipe.BaseServings,
            recipe.ImageKey,
            recipe.SourceUrl,
            statuses,
            updatedAt,
            text)
        {
            ImageAttribution = recipe.ImageAttribution,
            ImageSourceUrl = recipe.ImageSourceUrl,
            AuthorId = recipe.AuthorId,
            ContentSource = recipe.ContentSource,
            Nutrition = nutrition,
            AuthorName = string.IsNullOrWhiteSpace(recipe.AuthorName) ? null : recipe.AuthorName.Trim(),
        };
    }

    private async Task<RecipeDetailText> LoadTextAsync(
        Guid recipeId,
        Language language,
        string title,
        string? description,
        CancellationToken cancellationToken)
    {
        var lines = await (
                from i in db.RecipeIngredients.AsNoTracking()
                join p in db.Products on i.ProductId equals p.Id
                where i.RecipeId == recipeId
                orderby i.Position
                select new
                {
                    i.Id,
                    i.Position,
                    i.ProductId,
                    i.Quantity,
                    i.IsOptional,
                    p.Category,
                    p.IsPantryStaple,
                })
            .ToListAsync(cancellationToken);

        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var names = await db.ProductTranslations
            .AsNoTracking()
            .Where(t => productIds.Contains(t.ProductId) && (t.Lang == language || t.Lang == Language.Bg))
            .Select(t => new { t.ProductId, t.Lang, t.Name, t.Status })
            .ToListAsync(cancellationToken);

        var notes = await (
                from n in db.RecipeIngredientTranslations.AsNoTracking()
                join i in db.RecipeIngredients on n.RecipeIngredientId equals i.Id
                where i.RecipeId == recipeId && n.Lang == language
                select new { n.RecipeIngredientId, n.Note })
            .ToDictionaryAsync(n => n.RecipeIngredientId, n => n.Note, cancellationToken);

        var steps = await db.RecipeSteps
            .AsNoTracking()
            .Where(s => s.RecipeId == recipeId)
            .OrderBy(s => s.Order)
            .Select(s => new
            {
                s.Order,
                Text = s.Translations.Where(t => t.Lang == language).Select(t => t.Text).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var nameByProduct = names
            .GroupBy(n => n.ProductId)
            .ToDictionary(
                g => g.Key,
                g => (g.FirstOrDefault(n => n.Lang == language)
                    ?? g.FirstOrDefault(n => n.Status == TranslationStatus.Source)
                    ?? g.FirstOrDefault(n => n.Lang == Language.Bg)
                    ?? g.First()).Name);

        var ingredients = lines
            .Select(l => new RecipeDetailIngredient(
                l.Position,
                l.ProductId,
                nameByProduct.GetValueOrDefault(l.ProductId, string.Empty),
                l.Category,
                l.IsPantryStaple,
                l.Quantity,
                l.IsOptional,
                notes.GetValueOrDefault(l.Id)))
            .ToList();

        return new RecipeDetailText(
            language,
            title,
            description,
            ingredients,
            [.. steps.Select(s => new RecipeDetailStep(s.Order, s.Text ?? string.Empty))]);
    }
}
