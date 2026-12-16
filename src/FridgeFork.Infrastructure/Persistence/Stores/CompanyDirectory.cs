using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Who belongs to which organization. Every call reads the database (no claims), no tracking.</summary>
public sealed class CompanyDirectory(FridgeForkDbContext db) : ICompanyDirectory
{
    public async Task<CompanyAdminContext?> GetCompanyAdminContextAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId
                && u.DeletedAt == null
                && u.OrganizationId != null
                && db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.CompanyAdmin)))
            .Join(db.Organizations.AsNoTracking(), u => u.OrganizationId, o => o.Id, (u, o) => new { o.Id, o.Name, o.DeactivatedAt, o.Plan, o.BusinessKitchens, o.BusinessExpiresAt })
            .Take(1)
            .ToListAsync(cancellationToken);

        return rows.Count == 0 ? null : new CompanyAdminContext(rows[0].Id, rows[0].Name, rows[0].DeactivatedAt is null, rows[0].Plan, rows[0].BusinessKitchens, Utc(rows[0].BusinessExpiresAt));
    }

    public async Task<CompanyMembership?> OrganizationOfAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.OrganizationId != null)
            .Join(
                db.Organizations.AsNoTracking(),
                u => u.OrganizationId,
                o => o.Id,
                (u, o) => new
                {
                    o.Id,
                    o.Name,
                    o.DeactivatedAt,
                    o.Plan,
                    o.BusinessKitchens,
                    o.BusinessExpiresAt,
                    IsCompanyAdmin = db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.CompanyAdmin)),
                })
            .Take(1)
            .ToListAsync(cancellationToken);

        return rows.Count == 0 ? null : new CompanyMembership(rows[0].Id, rows[0].Name, rows[0].DeactivatedAt is null, rows[0].IsCompanyAdmin, rows[0].Plan, rows[0].BusinessKitchens, Utc(rows[0].BusinessExpiresAt));
    }

    private static DateTimeOffset? Utc(DateTime? v) =>
        v is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : null;

    public async Task<bool> ShareOrganizationAsync(Guid viewerId, Guid authorId, CancellationToken cancellationToken)
    {
        var users = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == viewerId || u.Id == authorId)
            .Select(u => new { u.Id, u.OrganizationId, u.DeletedAt })
            .ToListAsync(cancellationToken);

        var author = users.FirstOrDefault(u => u.Id == authorId);
        var viewer = users.FirstOrDefault(u => u.Id == viewerId);
        return author is { OrganizationId: not null, DeletedAt: null }
            && viewer is { OrganizationId: not null }
            && author.OrganizationId == viewer.OrganizationId;
    }

    public Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.OrganizationId == organizationId, cancellationToken);
}
