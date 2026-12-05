using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The Admin-managed retailer list (see <see cref="IRetailerStore"/>). Reads are <c>AsNoTracking</c> projections; the
/// visibility rule is applied in SQL. Each write is its own unit of work on a private context.
/// </summary>
public sealed class RetailerStore(DbContextOptions<FridgeForkDbContext> options) : IRetailerStore
{
    public async Task<ShopperRecord?> GetShopperAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId && u.DeletedAt == null)
            .Select(u => new
            {
                u.CountryCode,
                u.OrganizationId,
                Active = u.OrganizationId != null
                    && db.Organizations.Any(o => o.Id == u.OrganizationId && o.DeactivatedAt == null),
                OrganizationCountry = db.Organizations
                    .Where(o => o.Id == u.OrganizationId)
                    .Select(o => o.CountryCode)
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : new ShopperRecord(row.CountryCode, row.OrganizationId, row.Active, row.OrganizationCountry);
    }

    public async Task<IReadOnlyList<RetailerRecord>> ListAllVisibleAsync(RetailerViewer viewer, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await Visible(db, viewer)
            .OrderBy(r => r.CountryCode).ThenBy(r => r.SortOrder).ThenBy(r => r.Name).ThenBy(r => r.Code)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => ToRecord(r, 0))];
    }

    public async Task<RetailerRecord?> GetVisibleByCodeAsync(RetailerViewer viewer, string code, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await Visible(db, viewer).Where(r => r.Code == code).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToRecord(row, 0);
    }

    public async Task<IReadOnlyList<RetailerRecord>> ListAsync(string? countryCode, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var query = db.Retailers.AsNoTracking();
        if (countryCode is not null)
        {
            query = query.Where(r => r.CountryCode == countryCode);
        }

        var rows = await query
            .OrderBy(r => r.CountryCode).ThenBy(r => r.SortOrder).ThenBy(r => r.Name).ThenBy(r => r.Code)
            .Select(r => new { Retailer = r, Grants = db.RetailerAccessGrants.Count(g => g.RetailerId == r.Id) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(x => ToRecord(x.Retailer, x.Grants))];
    }

    public async Task<RetailerRecord?> GetAsync(Guid retailerId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.Retailers.AsNoTracking()
            .Where(r => r.Id == retailerId)
            .Select(r => new { Retailer = r, Grants = db.RetailerAccessGrants.Count(g => g.RetailerId == r.Id) })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToRecord(row.Retailer, row.Grants);
    }

    public async Task<RetailerWriteOutcome> CreateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (await db.Retailers.AnyAsync(r => r.Code == retailer.Code, cancellationToken))
        {
            return RetailerWriteOutcome.CodeTaken;
        }

        var entity = new Retailer { Id = retailer.Id, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        Apply(entity, retailer);
        db.Retailers.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return RetailerWriteOutcome.Done;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation)
        {
            return RetailerWriteOutcome.CodeTaken;
        }
    }

    public async Task<RetailerWriteOutcome> UpdateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var entity = await db.Retailers.FirstOrDefaultAsync(r => r.Id == retailer.Id, cancellationToken);
        if (entity is null)
        {
            return RetailerWriteOutcome.NotFound;
        }

        if (await db.Retailers.AnyAsync(r => r.Id != retailer.Id && r.Code == retailer.Code, cancellationToken))
        {
            return RetailerWriteOutcome.CodeTaken;
        }

        Apply(entity, retailer);
        if (db.ChangeTracker.HasChanges())
        {
            entity.UpdatedAt = nowUtc;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return RetailerWriteOutcome.Done;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation)
        {
            return RetailerWriteOutcome.CodeTaken;
        }
    }

    /// <summary>The visibility rule (plan section 6): enabled, and public or granted to the user or the active organization.</summary>
    internal static IQueryable<Retailer> Visible(FridgeForkDbContext db, RetailerViewer viewer)
    {
        var userId = viewer.UserId;
        var hasOrg = viewer.OrganizationId is not null;
        var orgId = viewer.OrganizationId ?? Guid.Empty;
        return db.Retailers.AsNoTracking().Where(r => r.IsEnabled
            && (r.Visibility == RetailerVisibility.Public
                || db.RetailerAccessGrants.Any(g => g.RetailerId == r.Id
                    && (g.UserId == userId || (hasOrg && g.OrganizationId == orgId)))));
    }

    private static void Apply(Retailer e, RetailerRecord r)
    {
        e.Code = r.Code;
        e.Name = r.Name;
        e.CountryCode = r.CountryCode;
        e.Kind = r.Kind;
        e.Visibility = r.Visibility;
        e.IsEnabled = r.IsEnabled;
        e.SortOrder = r.SortOrder;
        e.HomeUrl = r.HomeUrl;
        e.SearchUrlTemplate = r.SearchUrlTemplate;
        e.ProductUrlTemplate = r.ProductUrlTemplate;
        e.SearchLanguage = r.SearchLanguage;
        e.Capabilities = r.Capabilities;
    }

    private static RetailerRecord ToRecord(Retailer r, int grants) =>
        new(r.Id, r.Code, r.Name, r.CountryCode, r.Kind, r.Visibility, r.IsEnabled, r.SortOrder, r.HomeUrl,
            r.SearchUrlTemplate, r.ProductUrlTemplate, r.SearchLanguage, r.Capabilities, r.CreatedAt, r.UpdatedAt)
        {
            GrantCount = grants,
        };
}
