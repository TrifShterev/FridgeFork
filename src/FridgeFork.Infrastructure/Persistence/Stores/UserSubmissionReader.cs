using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>The admin queue of pending user recipes: one no-tracking projection per page, plus a count.</summary>
public sealed class UserSubmissionReader(FridgeForkDbContext db) : IUserSubmissionReader
{
    private static readonly TranslationStatus[] ShownStatuses = [TranslationStatus.Source, TranslationStatus.Reviewed, TranslationStatus.Machine];

    public Task<UserSubmissionPage> ListPendingAsync(int page, int pageSize, CancellationToken cancellationToken) =>
        ListPageAsync(db, Pending(), page, pageSize, cancellationToken);

    /// <summary>The page projection shared with the company queue (same rows shape, order and SubmittedAt rule).</summary>
    internal static async Task<UserSubmissionPage> ListPageAsync(
        FridgeForkDbContext db,
        IQueryable<Recipe> pending,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var total = await pending.CountAsync(cancellationToken);

        // SubmittedAt is the latest author submit or edit from the UserRecipeSubmissions ledger, which only the author's
        // own writes append to. An admin edit moves Recipe.UpdatedAt but neither this date nor the queue order.
        // Rows that predate the ledger fall back to UpdatedAt.
        var rows = await pending
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.AuthorId,
                SubmittedAt = r.Visibility == Visibility.Pending
                    ? db.UserRecipeSubmissions.Where(s => s.RecipeId == r.Id).Max(s => (DateTime?)s.At) ?? r.UpdatedAt
                    : r.UpdatedAt,
                r.Minutes,
                r.Course,
                r.Visibility,
                r.RequestedVisibility,
                AuthorName = db.Users.Where(u => u.Id == r.AuthorId).Select(u => u.DisplayName).FirstOrDefault(),
                Translations = r.Translations.Select(t => new { t.Lang, t.Title, t.Status }).ToList(),
            })
            .OrderBy(r => r.SubmittedAt)
            .ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(r =>
            {
                var source = r.Translations.FirstOrDefault(t => t.Status == TranslationStatus.Source) ?? r.Translations.FirstOrDefault();
                var shown = r.Translations
                    .Where(t => ShownStatuses.Contains(t.Status))
                    .Select(t => t.Lang)
                    .Distinct()
                    .OrderBy(l => l)
                    .ToList();
                return new UserSubmissionItem(
                    r.Id,
                    r.Slug,
                    source?.Title ?? string.Empty,
                    source?.Lang ?? Language.Bg,
                    r.AuthorId ?? Guid.Empty,
                    r.AuthorName,
                    r.SubmittedAt,
                    shown,
                    shown.Count < Enum.GetValues<Language>().Length,
                    r.Minutes,
                    r.Course,
                    r.Visibility,
                    r.RequestedVisibility);
            })
            .ToList();

        return new UserSubmissionPage(items, page, pageSize, total);
    }

    private IQueryable<Recipe> Pending() => PendingFilter(db.Recipes, db);

    public Task<int> CountPendingAsync(CancellationToken cancellationToken) => Pending().CountAsync(cancellationToken);

    /// <summary>The admin queue filter, shared with the company queue.</summary>
    internal static IQueryable<Recipe> PendingFilter(IQueryable<Recipe> recipes, FridgeForkDbContext db) =>
        recipes.AsNoTracking().Where(r =>
            r.Origin == Origin.User
            && r.DeletedAt == null
            && (r.Visibility == Visibility.Pending
                || (r.RequestedVisibility != null && (r.Visibility == Visibility.Public || r.Visibility == Visibility.Private)))
            && r.AuthorId != null
            && db.Users.Any(u => u.Id == r.AuthorId && u.DeletedAt == null));
}
