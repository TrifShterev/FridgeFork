using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Card data of the user recipes a viewer may use outside the catalogue index: the viewer's own approved recipes (Public or
/// Private) and colleagues' approved Private recipes in the same organization (not deleted, author not soft-deleted). One
/// no-tracking projection, with the titles and the required-product count in the same statement. Every other id is left out.
/// </summary>
public sealed class OwnRecipeCardReader(FridgeForkDbContext db) : IOwnRecipeCardReader
{
    public async Task<IReadOnlyList<OwnRecipeCard>> GetApprovedAsync(
        Guid viewerId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var ids = recipeIds.Distinct().ToList();
        var organizationId = await ViewerOrganizationAsync(db, viewerId, cancellationToken);
        var rows = await RecipeCards.Project(Qualifying(db, viewerId, organizationId).Where(r => ids.Contains(r.Id)), viewerId)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(RecipeCards.ToCard)];
    }

    public async Task<IReadOnlyList<OwnRecipeIngredients>> GetIngredientsAsync(
        Guid viewerId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return [];
        }

        var ids = recipeIds.Distinct().ToList();
        var organizationId = await ViewerOrganizationAsync(db, viewerId, cancellationToken);
        var recipes = await Qualifying(db, viewerId, organizationId)
            .Where(r => ids.Contains(r.Id))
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

    // Approved Private recipes of the viewer's colleagues (same non-null organization, author not soft-deleted).
    internal static IQueryable<Recipe> Colleagues(FridgeForkDbContext db, Guid viewerId, Guid organizationId) =>
        db.Recipes.AsNoTracking().Where(r =>
            r.Origin == Origin.User
            && r.DeletedAt == null
            && r.Visibility == Visibility.Private
            && r.AuthorId != null
            && r.AuthorId != viewerId
            && db.Users.Any(u => u.Id == r.AuthorId && u.DeletedAt == null && u.OrganizationId == organizationId));

    private static async Task<Guid?> ViewerOrganizationAsync(FridgeForkDbContext db, Guid viewerId, CancellationToken cancellationToken)
    {
        var orgs = await db.Users.AsNoTracking().Where(u => u.Id == viewerId).Select(u => u.OrganizationId).ToListAsync(cancellationToken);
        return orgs.Count == 0 ? null : orgs[0];
    }

    // Own approved recipes, plus (when the viewer has an organization) colleagues' approved Private ones.
    private static IQueryable<Recipe> Qualifying(FridgeForkDbContext db, Guid viewerId, Guid? organizationId)
    {
        var recipes = db.Recipes.AsNoTracking().Where(r => r.Origin == Origin.User && r.DeletedAt == null);
        if (organizationId is not { } org)
        {
            return recipes.Where(r => r.AuthorId == viewerId && (r.Visibility == Visibility.Public || r.Visibility == Visibility.Private));
        }

        return recipes.Where(r =>
            (r.AuthorId == viewerId && (r.Visibility == Visibility.Public || r.Visibility == Visibility.Private))
            || (r.Visibility == Visibility.Private
                && r.AuthorId != null
                && r.AuthorId != viewerId
                && db.Users.Any(u => u.Id == r.AuthorId && u.DeletedAt == null && u.OrganizationId == org)));
    }
}

/// <summary>The recipe card projection shared by the own-card reader and the company recipe reader.</summary>
internal static class RecipeCards
{
    public sealed record TitleRow(Language Lang, string Title, TranslationStatus Status);

    public sealed record Row(
        Guid Id,
        string Slug,
        Visibility Visibility,
        Course? Course,
        string? Cuisine,
        int Minutes,
        Difficulty? Difficulty,
        int BaseServings,
        string? ImageKey,
        int RequiredCount,
        bool IsOwn,
        List<TitleRow> Titles);

    public static IQueryable<Row> Project(IQueryable<Recipe> recipes, Guid viewerId) =>
        recipes.Select(r => new Row(
            r.Id,
            r.Slug,
            r.Visibility,
            r.Course,
            r.Cuisine,
            r.Minutes,
            r.Difficulty,
            r.BaseServings,
            r.ImageKey,
            r.Ingredients.Where(i => !i.IsOptional).Select(i => i.ProductId).Distinct().Count(),
            r.AuthorId == viewerId,
            r.Translations.Select(t => new TitleRow(t.Lang, t.Title, t.Status)).ToList()));

    public static OwnRecipeCard ToCard(Row r) =>
        new(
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
            [.. r.Titles.OrderBy(t => t.Lang).Select(t => new OwnRecipeTitle(t.Lang, t.Title, t.Status))],
            r.IsOwn);
}
