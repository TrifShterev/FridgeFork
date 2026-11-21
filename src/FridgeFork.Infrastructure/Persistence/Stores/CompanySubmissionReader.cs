using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The company admin's queue of private submissions: the admin queue filter and projection (shared with
/// <see cref="UserSubmissionReader"/>), narrowed to one organization and to requests for Private.
/// </summary>
public sealed class CompanySubmissionReader(FridgeForkDbContext db) : ICompanySubmissionReader
{
    public Task<UserSubmissionPage> ListPendingPrivateAsync(Guid organizationId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = UserSubmissionReader.PendingFilter(InOrganization(organizationId), db)
            .Where(r => r.RequestedVisibility == Visibility.Private);
        return UserSubmissionReader.ListPageAsync(db, query, page, pageSize, cancellationToken);
    }

    public Task<bool> IsInOrganizationAsync(Guid organizationId, Guid recipeId, CancellationToken cancellationToken) =>
        InOrganization(organizationId).AnyAsync(r => r.Id == recipeId, cancellationToken);

    private IQueryable<Recipe> InOrganization(Guid organizationId) =>
        db.Recipes.AsNoTracking().Where(r =>
            r.Origin == Origin.User
            && r.DeletedAt == null
            && r.AuthorId != null
            && db.Users.Any(u => u.Id == r.AuthorId && u.OrganizationId == organizationId && u.DeletedAt == null));
}
