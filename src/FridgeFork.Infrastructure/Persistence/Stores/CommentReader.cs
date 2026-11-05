using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Comment reads. All queries are no-tracking projections on the request's context with a small fixed number of round
/// trips (never one per thread). The author name is projected inline from the Identity user; the e-mail only leaves for
/// the admin list.
/// </summary>
public sealed class CommentReader(FridgeForkDbContext db) : ICommentReader
{
    private const string LikeEscape = "\\";

    public async Task<CommentRecipe?> GetRecipeAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        var row = await db.Recipes
            .AsNoTracking()
            .Where(r => r.Id == recipeId && r.DeletedAt == null)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Origin,
                r.Visibility,
                r.AuthorId,
                Translations = r.Translations.Select(t => new { t.Lang, t.Status }).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new CommentRecipe(
                row.Id,
                row.Slug,
                row.Origin,
                row.Visibility,
                row.AuthorId,
                row.Translations.ToDictionary(t => t.Lang, t => t.Status));
    }

    public async Task<CommentRecord?> GetAsync(Guid commentId, CancellationToken cancellationToken)
    {
        var row = await Records(db.Comments.AsNoTracking().Where(c => c.Id == commentId)).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToRecord(row);
    }

    public async Task<CommentThreadPage> GetThreadPageAsync(Guid recipeId, int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        // A counted thread = a root with at least one comment (itself or a reply) that is not removed.
        var roots = db.Comments
            .AsNoTracking()
            .Where(c => c.RecipeId == recipeId
                && c.ThreadId == null
                && db.Comments.Any(x => x.RecipeId == recipeId
                    && (x.Id == c.Id || x.ThreadId == c.Id)
                    && x.DeletedAt == null
                    && x.HiddenAt == null));

        var total = await roots.CountAsync(cancellationToken);
        if (total == 0)
        {
            return new CommentThreadPage([], 0);
        }

        var rootIds = await roots
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);
        if (rootIds.Count == 0)
        {
            return new CommentThreadPage([], total);
        }

        // One query for the roots and all their replies. The SQL ordering (CreatedAt, Id) is kept: uniqueidentifier
        // sorts differently in SQL Server and in .NET, so the replies are not re-sorted in memory.
        var rows = await Records(db.Comments
                .AsNoTracking()
                .Where(c => c.RecipeId == recipeId && (rootIds.Contains(c.Id) || (c.ThreadId != null && rootIds.Contains(c.ThreadId.Value))))
                .OrderBy(c => c.CreatedAt)
                .ThenBy(c => c.Id))
            .ToListAsync(cancellationToken);

        var records = rows.Select(ToRecord).ToList();
        var repliesByRoot = records
            .Where(c => c.ThreadId is not null)
            .GroupBy(c => c.ThreadId!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CommentRecord>)g.ToList());
        var rootsById = records.Where(c => c.ThreadId is null).ToDictionary(c => c.Id);

        var threads = new List<CommentThreadRecord>(rootIds.Count);
        foreach (var id in rootIds)
        {
            if (rootsById.TryGetValue(id, out var root))
            {
                threads.Add(new CommentThreadRecord(root, repliesByRoot.GetValueOrDefault(id) ?? []));
            }
        }

        return new CommentThreadPage(threads, total);
    }

    public async Task<CommentActivity> GetAuthorActivityAsync(Guid authorId, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        var activity = await db.Comments
            .AsNoTracking()
            .Where(c => c.AuthorId == authorId && c.CreatedAt >= sinceUtc)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(c => (DateTime?)c.CreatedAt) })
            .FirstOrDefaultAsync(cancellationToken);

        return activity is null ? new CommentActivity(0, null) : new CommentActivity(activity.Count, activity.Oldest);
    }

    public async Task<AdminCommentPage> ListForAdminAsync(AdminCommentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var comments = db.Comments
            .AsNoTracking()
            .Where(c => db.Recipes.Any(r => r.Id == c.RecipeId && r.DeletedAt == null));

        comments = query.Status switch
        {
            AdminCommentStatus.Visible => comments.Where(c => c.DeletedAt == null && c.HiddenAt == null),
            AdminCommentStatus.Hidden => comments.Where(c => c.HiddenAt != null),
            AdminCommentStatus.Deleted => comments.Where(c => c.DeletedAt != null),
            _ => comments,
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = RecipeFilters.LikePattern(query.Search);
            comments = comments.Where(c =>
                EF.Functions.Like(EF.Functions.Collate(c.Body, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)
                || db.Users.Any(u => u.Id == c.AuthorId
                    && (EF.Functions.Like(EF.Functions.Collate(u.DisplayName!, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)
                        || EF.Functions.Like(EF.Functions.Collate(u.Email!, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)))
                || db.RecipeTranslations.Any(t => t.RecipeId == c.RecipeId
                    && EF.Functions.Like(EF.Functions.Collate(t.Title, FridgeForkDbContext.DatabaseCollation), pattern, LikeEscape)));
        }

        var total = await comments.CountAsync(cancellationToken);
        if (total == 0)
        {
            return new AdminCommentPage([], 0);
        }

        var rows = await comments
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new
            {
                c.Id,
                c.RecipeId,
                c.AuthorId,
                AuthorName = db.Users.Where(u => u.Id == c.AuthorId).Select(u => u.DisplayName).FirstOrDefault(),
                AuthorEmail = db.Users.Where(u => u.Id == c.AuthorId).Select(u => u.Email).FirstOrDefault(),
                c.ThreadId,
                c.ReplyToId,
                c.Body,
                c.CreatedAt,
                c.EditedAt,
                c.EditedByAdmin,
                c.DeletedAt,
                c.HiddenAt,
            })
            .ToListAsync(cancellationToken);

        var recipeIds = rows.Select(r => r.RecipeId).Distinct().ToList();
        var recipes = await db.Recipes
            .AsNoTracking()
            .Where(r => recipeIds.Contains(r.Id))
            .Select(r => new
            {
                r.Id,
                r.Slug,
                Titles = r.Translations.Select(t => new { t.Lang, t.Status, t.Title }).ToList(),
            })
            .ToListAsync(cancellationToken);
        var recipeById = recipes.ToDictionary(r => r.Id);

        var items = rows
            .Select(r =>
            {
                var recipe = recipeById.GetValueOrDefault(r.RecipeId);
                var slug = recipe?.Slug ?? string.Empty;
                var title = recipe is null
                    ? slug
                    : (recipe.Titles.FirstOrDefault(t => t.Lang == query.Language)
                        ?? recipe.Titles.FirstOrDefault(t => t.Status == TranslationStatus.Source)
                        ?? recipe.Titles.OrderBy(t => t.Lang).FirstOrDefault())?.Title ?? slug;
                return new AdminCommentRow(
                    r.Id,
                    r.RecipeId,
                    slug,
                    title,
                    r.AuthorId,
                    r.AuthorName,
                    r.AuthorEmail,
                    r.ThreadId,
                    r.ReplyToId,
                    r.Body,
                    r.CreatedAt,
                    r.EditedAt,
                    r.EditedByAdmin,
                    r.DeletedAt,
                    r.HiddenAt);
            })
            .ToList();

        return new AdminCommentPage(items, total);
    }

    private sealed record Row(
        Guid Id,
        Guid RecipeId,
        Guid? AuthorId,
        string? AuthorName,
        Guid? ThreadId,
        Guid? ReplyToId,
        string Body,
        DateTime CreatedAt,
        DateTime? EditedAt,
        bool EditedByAdmin,
        DateTime? DeletedAt,
        DateTime? HiddenAt);

    private IQueryable<Row> Records(IQueryable<Comment> comments) =>
        comments.Select(c => new Row(
            c.Id,
            c.RecipeId,
            c.AuthorId,
            db.Users.Where(u => u.Id == c.AuthorId).Select(u => u.DisplayName).FirstOrDefault(),
            c.ThreadId,
            c.ReplyToId,
            c.Body,
            c.CreatedAt,
            c.EditedAt,
            c.EditedByAdmin,
            c.DeletedAt,
            c.HiddenAt));

    private static CommentRecord ToRecord(Row r) =>
        new(r.Id, r.RecipeId, r.AuthorId, r.AuthorName, r.ThreadId, r.ReplyToId, r.Body, r.CreatedAt, r.EditedAt, r.EditedByAdmin, r.DeletedAt, r.HiddenAt);
}
