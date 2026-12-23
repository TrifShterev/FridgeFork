using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Reads the whole catalogue for the in-memory index with a handful of set-based, no-tracking projections
/// (recipes, ingredient lines, titles, products, product names): five round trips whatever the catalogue size.
/// </summary>
public sealed class CatalogueReader(FridgeForkDbContext db) : ICatalogueReader
{
    public async Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken)
    {
        var recipes = db.Recipes.Where(r => r.Visibility == Visibility.Public && r.DeletedAt == null);
        var (rows, _) = await ReadRecipesAsync(recipes, cancellationToken);

        // Products are read after the recipes, so every product a recipe references is already there.
        var products = await ReadProductsAsync(db.Products, cancellationToken);
        return new CatalogueSnapshot(rows, products);
    }

    public async Task<CatalogueSnapshot> ReadRecipesAsync(
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return CatalogueSnapshot.Empty;
        }

        var ids = recipeIds.Distinct().ToList();
        var recipes = db.Recipes.Where(r => ids.Contains(r.Id) && r.DeletedAt == null);
        var (rows, productIds) = await ReadRecipesAsync(recipes, cancellationToken);
        if (productIds.Count == 0)
        {
            return new CatalogueSnapshot(rows, []);
        }

        var products = await ReadProductsAsync(db.Products.Where(p => productIds.Contains(p.Id)), cancellationToken);
        return new CatalogueSnapshot(rows, products);
    }

    private async Task<(IReadOnlyList<CatalogueRecipeRow> Rows, List<Guid> ProductIds)> ReadRecipesAsync(
        IQueryable<Recipe> recipes,
        CancellationToken cancellationToken)
    {
        var heads = await recipes
            .AsNoTracking()
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Origin,
                r.Visibility,
                r.Course,
                r.Cuisine,
                r.Minutes,
                r.Difficulty,
                r.BaseServings,
                r.ImageKey,
                r.IsMediterranean,
                r.ContentSource,
                TranslationUpdatedAt = r.Translations.Max(t => (DateTime?)t.UpdatedAt),
                r.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        // Applied as a lookup (a left join): a recipe without a row, or with an Unavailable row that is neither hidden nor accepted, has no card value.
        var nutritionByRecipe = (await (
                from n in db.RecipeNutrition.AsNoTracking()
                join r in recipes on n.RecipeId equals r.Id
                where n.Status != NutritionStatus.Unavailable || n.HiddenByAdmin || n.ReviewAcceptedRules != null
                select new
                {
                    n.RecipeId,
                    n.Status,
                    n.EnergyKcal,
                    n.ProteinG,
                    n.CarbohydrateG,
                    n.FatG,
                    n.BaseServings,
                    n.NeedsReview,
                    n.HiddenByAdmin,
                    n.ReviewRules,
                    n.ReviewAcceptedRules,
                    n.ReviewAcceptedKcalPerServing,
                })
            .ToListAsync(cancellationToken))
            .ToDictionary(
                n => n.RecipeId,
                n => new CatalogueNutritionRow(n.Status, n.EnergyKcal, n.ProteinG, n.CarbohydrateG, n.FatG, n.BaseServings, n.NeedsReview, n.HiddenByAdmin)
                {
                    ReviewRules = n.ReviewRules,
                    ReviewAcceptance = RecipeReviewAcceptance.From(n.ReviewAcceptedRules, n.ReviewAcceptedKcalPerServing),
                });

        var lines = await (
                from i in db.RecipeIngredients.AsNoTracking()
                join r in recipes on i.RecipeId equals r.Id
                orderby i.RecipeId, i.Position
                select new { i.RecipeId, i.ProductId, i.IsOptional })
            .ToListAsync(cancellationToken);

        var titles = await (
                from t in db.RecipeTranslations.AsNoTracking()
                join r in recipes on t.RecipeId equals r.Id
                select new { t.RecipeId, t.Lang, t.Title, t.Status })
            .ToListAsync(cancellationToken);

        var linesByRecipe = lines.ToLookup(l => l.RecipeId, l => new CatalogueIngredientRow(l.ProductId, l.IsOptional));
        var titlesByRecipe = titles.ToLookup(t => t.RecipeId, t => new CatalogueRecipeTextRow(t.Lang, t.Title, t.Status));

        var rows = heads
            .Select(h => new CatalogueRecipeRow(
                h.Id,
                h.Slug,
                h.Origin,
                h.Visibility,
                h.Course,
                h.Cuisine,
                h.Minutes,
                h.Difficulty,
                h.BaseServings,
                h.ImageKey,
                [.. linesByRecipe[h.Id]],
                [.. titlesByRecipe[h.Id].OrderBy(t => t.Lang)])
            {
                IsMediterranean = h.IsMediterranean,
                ContentSource = h.ContentSource,
                Nutrition = nutritionByRecipe.GetValueOrDefault(h.Id),
                UpdatedAt = h.TranslationUpdatedAt is { } tu && tu > h.UpdatedAt ? tu : h.UpdatedAt,
            })
            .ToList();

        return (rows, lines.Select(l => l.ProductId).Distinct().ToList());
    }

    private static async Task<IReadOnlyList<CatalogueProductRow>> ReadProductsAsync(
        IQueryable<Product> products,
        CancellationToken cancellationToken)
    {
        var heads = await products
            .AsNoTracking()
            .Select(p => new { p.Id, p.Category, p.IsPantryStaple, p.Status, p.DietTraits, p.DietStatus, p.Allergens, p.AllergenStatus })
            .ToListAsync(cancellationToken);

        var names = await products
            .AsNoTracking()
            .SelectMany(p => p.Translations)
            .Select(t => new { t.ProductId, t.Lang, t.Name, t.Synonyms, t.Status })
            .ToListAsync(cancellationToken);

        var namesByProduct = names.ToLookup(
            n => n.ProductId,
            n => new CatalogueProductNameRow(n.Lang, n.Name, n.Synonyms ?? [], n.Status));

        return heads
            .Select(h => new CatalogueProductRow(
                h.Id,
                h.Category,
                h.IsPantryStaple,
                h.Status,
                [.. namesByProduct[h.Id].OrderBy(n => n.Lang)])
            {
                DietTraits = h.DietTraits,
                IsDietClassified = h.DietStatus != ClassificationStatus.Unclassified,

                // Only reviewed values: an AI draft must never reach the index.
                Allergens = h.AllergenStatus == ClassificationStatus.Confirmed ? h.Allergens : Allergen.None,
                IsAllergenConfirmed = h.AllergenStatus == ClassificationStatus.Confirmed,
            })
            .ToList();
    }
}
