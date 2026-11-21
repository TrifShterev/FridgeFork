using FridgeFork.Application.Abstractions.Saved;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// Recipes shared inside a company: colleagues' approved <b>Private</b> user recipes (<c>GET /api/v1/me/company-recipes</c>).
/// A company-shared recipe is never in the in-memory catalogue index (it is Private), so it is hidden from the public,
/// from search and from matching; members find it here. Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores/CompanyRecipeReader</c>), registered <b>scoped</b> by <c>AddPersistence()</c>.
/// Read-only (<c>AsNoTracking</c>), never EF types.
/// </summary>
public interface ICompanyRecipeReader
{
    /// <summary>
    /// A page of the recipes shared with <paramref name="viewerId"/>: <c>Origin = User</c>, <c>DeletedAt</c> null,
    /// <c>Visibility = Private</c> (approved; never Pending or Rejected, never Public), <c>AuthorId</c> not null and
    /// <b>not</b> <paramref name="viewerId"/>, the author is <b>not soft-deleted</b>, and the author's
    /// <c>OrganizationId</c> equals the viewer's (both non-null; the organization's active state does not matter).
    /// Ordered by the recipe's <c>UpdatedAt</c> descending, then id. A viewer without an organization gets an empty
    /// page (<c>TotalCount</c> 0). Each card is built exactly like <see cref="IOwnRecipeCardReader.GetApprovedAsync"/>
    /// does, with <see cref="OwnRecipeCard.IsOwn"/> = false. One query for the page (titles and required counts in the
    /// same projection; no N+1) and one for the total. <paramref name="page"/> is 1-based, <paramref name="pageSize"/>
    /// 1..100 (checked by the caller).
    /// </summary>
    /// <param name="viewerId">The signed-in member (from the access token).</param>
    /// <param name="page">1-based page.</param>
    /// <param name="pageSize">1..100.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<CompanyRecipePage> ListSharedAsync(Guid viewerId, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>A page of company-shared recipes (see <see cref="ICompanyRecipeReader.ListSharedAsync"/>).</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Recipes shared with the viewer.</param>
public sealed record CompanyRecipePage(IReadOnlyList<CompanyRecipeCard> Items, int TotalCount);

/// <summary>A colleague's approved private recipe.</summary>
/// <param name="Card">The card data (<see cref="OwnRecipeCard.IsOwn"/> = false, <see cref="OwnRecipeCard.Visibility"/> = Private).</param>
/// <param name="AuthorId">The colleague who wrote it.</param>
/// <param name="AuthorName">The colleague's display name, or null.</param>
/// <param name="UpdatedAt">The recipe's <c>UpdatedAt</c> (UTC); the list is ordered by it.</param>
public sealed record CompanyRecipeCard(OwnRecipeCard Card, Guid AuthorId, string? AuthorName, DateTime UpdatedAt);
