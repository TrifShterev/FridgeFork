using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>The admin review queue: catalogue recipes with their EN/FI translation states.</summary>
public sealed class ReviewQueueReader(FridgeForkDbContext db) : IReviewQueueReader
{
    public async Task<ReviewQueuePage> GetPageAsync(ReviewQueueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var filter = query.Filter;
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        // Every filter field except the status: the base of the per-status counts.
        var withoutStatus = db.CatalogueRecipes().ApplyFilter(filter);

        var languages = filter.Lang is { } lang ? new[] { lang } : RecipeFilters.ReviewedLanguages;
        var countRows = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => t.Status != TranslationStatus.Source
                && languages.Contains(t.Lang)
                && withoutStatus.Select(r => r.Id).Contains(t.RecipeId))
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var counts = countRows.ToDictionary(c => c.Status, c => c.Count);

        var matching = filter.Status is { } status
            ? withoutStatus.WithTranslationStatus(filter.Lang, status)
            : withoutStatus;

        var total = await matching.CountAsync(cancellationToken);

        var rows = await matching
            .AsNoTracking()
            .OrderBy(r => r.Translations.Where(t => t.Status == TranslationStatus.Source).Select(t => t.Title).FirstOrDefault()
                ?? r.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Title).FirstOrDefault())
            .ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                TitleBg = r.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Title).FirstOrDefault(),
                SourceLang = r.Translations.Where(t => t.Status == TranslationStatus.Source).Select(t => (Language?)t.Lang).FirstOrDefault(),
                SourceTitle = r.Translations.Where(t => t.Status == TranslationStatus.Source).Select(t => t.Title).FirstOrDefault(),
                r.Course,
                r.Cuisine,
                r.ClassificationStatus,
                r.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        var pageIds = rows.Select(r => r.Id).ToList();
        var translations = pageIds.Count == 0
            ? []
            : await db.RecipeTranslations
                .AsNoTracking()
                .Where(t => t.Status != TranslationStatus.Source && pageIds.Contains(t.RecipeId))
                .Select(t => new { t.RecipeId, t.Lang, t.Title, t.Status, t.ReviewedAt })
                .ToListAsync(cancellationToken);
        var byRecipe = translations.ToLookup(
            t => t.RecipeId,
            t => new ReviewQueueTranslation(t.Lang, t.Title, t.Status, t.ReviewedAt));

        var items = rows
            .Select(r => new ReviewQueueItem(
                r.Id,
                r.Slug,
                r.TitleBg ?? string.Empty,
                r.Course,
                r.Cuisine,
                r.ClassificationStatus,
                [.. byRecipe[r.Id].OrderBy(t => t.Lang)],
                r.UpdatedAt)
            {
                SourceLang = r.SourceLang,
                SourceTitle = r.SourceTitle,
            })
            .ToList();

        return new ReviewQueuePage(items, page, pageSize, total, counts);
    }
}
