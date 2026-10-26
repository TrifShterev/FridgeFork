using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Review progress of the catalogue translations, for the go-live dashboard and the deploy gate.</summary>
public sealed class GoLiveStatsReader(FridgeForkDbContext db) : IGoLiveStatsReader
{
    public async Task<GoLiveStats> GetAsync(DateTime approvalsSinceUtc, CancellationToken cancellationToken)
    {
        var recipes = db.CatalogueRecipes().Select(r => r.Id);
        var total = await recipes.CountAsync(cancellationToken);

        var perLanguage = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => t.Lang != Language.Bg && recipes.Contains(t.RecipeId))
            .GroupBy(t => t.Lang)
            .Select(g => new
            {
                Lang = g.Key,
                Total = g.Count(),
                Reviewed = g.Count(t => t.Status == TranslationStatus.Reviewed),
            })
            .ToListAsync(cancellationToken);

        var since = DateTime.SpecifyKind(approvalsSinceUtc, DateTimeKind.Utc);
        var approvals = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => t.Lang != Language.Bg
                && t.Status == TranslationStatus.Reviewed
                && t.ReviewedAt != null
                && t.ReviewedAt >= since
                && recipes.Contains(t.RecipeId))
            .Select(t => new { t.Lang, ReviewedAt = t.ReviewedAt!.Value })
            .ToListAsync(cancellationToken);

        var languages = RecipeFilters.ReviewedLanguages
            .Select(lang =>
            {
                var counts = perLanguage.FirstOrDefault(c => c.Lang == lang);
                var weekly = approvals
                    .Where(a => a.Lang == lang)
                    .GroupBy(a => MondayOf(DateOnly.FromDateTime(a.ReviewedAt)))
                    .OrderBy(g => g.Key)
                    .Select(g => new WeeklyApprovals(g.Key, g.Count()))
                    .ToList();
                return new GoLiveLanguageStats(lang, counts?.Reviewed ?? 0, counts?.Total ?? 0, weekly);
            })
            .ToList();

        return new GoLiveStats(total, languages);
    }

    private static DateOnly MondayOf(DateOnly date) =>
        date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
