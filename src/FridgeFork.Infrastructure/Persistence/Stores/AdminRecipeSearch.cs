using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The admin recipe list: one COUNT, one page query (ordered, projected, no tracking) and one query for the page's
/// translations. Text search is a parameterized, escaped LIKE under the accent- and case-insensitive collation.
/// </summary>
public sealed class AdminRecipeSearch(FridgeForkDbContext db) : IAdminRecipeSearch
{
    public async Task<AdminRecipeSearchPage> SearchAsync(AdminRecipeSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var recipes = Filter(db.Recipes.AsNoTracking(), query);
        var total = await recipes.CountAsync(cancellationToken);
        if (total == 0)
        {
            return new AdminRecipeSearchPage([], 0);
        }

        var rows = await Order(recipes, query)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Origin,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Difficulty,
                r.ClassificationStatus,
                r.Minutes,
                r.BaseServings,
                IngredientCount = r.Ingredients.Count(),
                StepCount = r.Steps.Count(),
                HasImage = r.ImageKey != null,
                r.CreatedAt,
                r.UpdatedAt,
                r.DeletedAt,
            })
            .ToListAsync(cancellationToken);

        var ids = rows.Select(r => r.Id).ToList();
        var texts = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => ids.Contains(t.RecipeId))
            .Select(t => new { t.RecipeId, t.Lang, t.Title, t.Status })
            .ToListAsync(cancellationToken);
        var textsByRecipe = texts.ToLookup(t => t.RecipeId, t => new AdminRecipeSummaryText(t.Lang, t.Title, t.Status));

        var items = rows
            .Select(r => new AdminRecipeSummary(
                r.Id,
                r.Slug,
                r.Origin,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Difficulty,
                r.ClassificationStatus,
                r.Minutes,
                r.BaseServings,
                r.IngredientCount,
                r.StepCount,
                r.HasImage,
                [.. textsByRecipe[r.Id].OrderBy(t => t.Lang)],
                r.CreatedAt,
                r.UpdatedAt,
                r.DeletedAt))
            .ToList();

        return new AdminRecipeSearchPage(items, total);
    }

    private IQueryable<Recipe> Filter(IQueryable<Recipe> recipes, AdminRecipeSearchQuery query)
    {
        recipes = query.Deleted switch
        {
            DeletedFilter.Exclude => recipes.Where(r => r.DeletedAt == null),
            DeletedFilter.Only => recipes.Where(r => r.DeletedAt != null),
            _ => recipes,
        };

        if (query.Origin is { } origin)
        {
            recipes = recipes.Where(r => r.Origin == origin);
        }

        if (query.Visibility is { } visibility)
        {
            recipes = recipes.Where(r => r.Visibility == visibility);
        }

        if (query.Course is { } course)
        {
            recipes = recipes.Where(r => r.Course == course);
        }

        if (!string.IsNullOrWhiteSpace(query.Cuisine))
        {
            var cuisine = query.Cuisine.Trim().ToLowerInvariant();
            recipes = recipes.Where(r => r.Cuisine == cuisine);
        }

        if (query.Difficulty is { } difficulty)
        {
            recipes = recipes.Where(r => r.Difficulty == difficulty);
        }

        if (query.Classification is { } classification)
        {
            recipes = recipes.Where(r => r.ClassificationStatus == classification);
        }

        recipes = recipes.WithinCookingTime(query.MinMinutes, query.MaxMinutes);

        foreach (var (lang, state) in query.TranslationStates)
        {
            var language = lang;
            if (state == TranslationStateFilter.Missing)
            {
                recipes = recipes.Where(r => !r.Translations.Any(t => t.Lang == language));
            }
            else
            {
                var status = (TranslationStatus)(int)state;
                recipes = recipes.Where(r => r.Translations.Any(t => t.Lang == language && t.Status == status));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var pattern = RecipeFilters.LikePattern(query.Text);
            const string escape = "\\";
            recipes = recipes.Where(r =>
                EF.Functions.Like(EF.Functions.Collate(r.Slug, FridgeForkDbContext.DatabaseCollation), pattern, escape)
                || r.Translations.Any(t =>
                    EF.Functions.Like(EF.Functions.Collate(t.Title, FridgeForkDbContext.DatabaseCollation), pattern, escape))
                || r.Ingredients.Any(i => db.ProductTranslations.Any(p =>
                    p.ProductId == i.ProductId
                    && EF.Functions.Like(EF.Functions.Collate(p.Name, FridgeForkDbContext.DatabaseCollation), pattern, escape))));
        }

        return recipes;
    }

    private static IQueryable<Recipe> Order(IQueryable<Recipe> recipes, AdminRecipeSearchQuery query)
    {
        var lang = query.DisplayLang;
        return query.Sort switch
        {
            AdminRecipeSort.UpdatedAsc => recipes.OrderBy(r => r.UpdatedAt).ThenBy(r => r.Id),
            AdminRecipeSort.CreatedDesc => recipes.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id),
            AdminRecipeSort.CreatedAsc => recipes.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id),
            AdminRecipeSort.MinutesAsc => recipes.OrderBy(r => r.Minutes).ThenBy(r => r.Id),
            AdminRecipeSort.MinutesDesc => recipes.OrderByDescending(r => r.Minutes).ThenBy(r => r.Id),
            AdminRecipeSort.TitleAsc => recipes
                .OrderBy(r => r.Translations.Where(t => t.Lang == lang).Select(t => t.Title).FirstOrDefault()
                    ?? r.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Title).FirstOrDefault())
                .ThenBy(r => r.Id),
            AdminRecipeSort.TitleDesc => recipes
                .OrderByDescending(r => r.Translations.Where(t => t.Lang == lang).Select(t => t.Title).FirstOrDefault()
                    ?? r.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Title).FirstOrDefault())
                .ThenBy(r => r.Id),
            _ => recipes.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id),
        };
    }
}
