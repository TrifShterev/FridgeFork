using FridgeFork.Application.Abstractions.Companies;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Colleagues' approved Private recipes (company-shared): one page projection plus a count. No tracking.</summary>
public sealed class CompanyRecipeReader(FridgeForkDbContext db) : ICompanyRecipeReader
{
    public async Task<CompanyRecipePage> ListSharedAsync(Guid viewerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var orgs = await db.Users.AsNoTracking().Where(u => u.Id == viewerId).Select(u => u.OrganizationId).ToListAsync(cancellationToken);
        if (orgs.Count == 0 || orgs[0] is not { } organizationId)
        {
            return new CompanyRecipePage([], 0);
        }

        var shared = OwnRecipeCardReader.Colleagues(db, viewerId, organizationId);
        var total = await shared.CountAsync(cancellationToken);

        var rows = await shared
            .OrderByDescending(r => r.UpdatedAt)
            .ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new
            {
                Card = new RecipeCards.Row(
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
                    false,
                    r.Translations.Select(t => new RecipeCards.TitleRow(t.Lang, t.Title, t.Status)).ToList()),
                AuthorId = r.AuthorId!.Value,
                AuthorName = db.Users.Where(u => u.Id == r.AuthorId).Select(u => u.DisplayName).FirstOrDefault(),
                r.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        return new CompanyRecipePage(
            [.. rows.Select(r => new CompanyRecipeCard(RecipeCards.ToCard(r.Card), r.AuthorId, r.AuthorName, r.UpdatedAt))],
            total);
    }
}
