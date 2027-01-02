using System.Data;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Organizations managed by the SuperAdmin. Reads are no-tracking projections with the member counts in the same
/// statement; each write is its own unit of work on a private context. A unique-key violation on the normalized registry
/// id is reported as <see cref="OrganizationWriteOutcome.RegistryIdTaken"/>.
/// </summary>
public sealed class OrganizationStore(DbContextOptions<FridgeForkDbContext> options) : IOrganizationStore
{
    public async Task<OrganizationPage> ListAsync(OrganizationQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        await using var db = new FridgeForkDbContext(options);
        var organizations = db.Organizations.AsNoTracking();

        organizations = query.Status switch
        {
            OrganizationStatusFilter.Active => organizations.Where(o => o.DeactivatedAt == null),
            OrganizationStatusFilter.Deactivated => organizations.Where(o => o.DeactivatedAt != null),
            _ => organizations,
        };

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var text = query.Text.Trim();
            var normalized = OrganizationRegistryId.Normalize(text);
            organizations = normalized.Length == 0
                ? organizations.Where(o => o.Name.Contains(text) || o.RegistryId.Contains(text))
                : organizations.Where(o => o.Name.Contains(text) || o.RegistryId.Contains(text) || o.NormalizedRegistryId.Contains(normalized));
        }

        var total = await organizations.CountAsync(cancellationToken);

        var companyAdminRoleId = await CompanyAdminRoleIdAsync(db, cancellationToken);
        var rows = await organizations
            .OrderBy(o => o.Name)
            .ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new
            {
                o.Id,
                o.Name,
                o.RegistryId,
                o.CountryCode,
                o.CreatedAt,
                o.DeactivatedAt,
                MemberCount = db.Users.Count(u => u.OrganizationId == o.Id && u.DeletedAt == null),
                CompanyAdminCount = db.Users.Count(u => u.OrganizationId == o.Id
                    && u.DeletedAt == null
                    && db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == companyAdminRoleId)),
            })
            .ToListAsync(cancellationToken);

        return new OrganizationPage(
            [.. rows.Select(r => new OrganizationSummary(r.Id, r.Name, r.RegistryId, r.CountryCode, r.CreatedAt, r.DeactivatedAt, r.MemberCount, r.CompanyAdminCount))],
            total);
    }

    public async Task<OrganizationDetail?> GetAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, cancellationToken);
        if (org is null)
        {
            return null;
        }

        var companyAdminRoleId = await CompanyAdminRoleIdAsync(db, cancellationToken);
        var memberCount = await db.Users.AsNoTracking().CountAsync(u => u.OrganizationId == organizationId && u.DeletedAt == null, cancellationToken);
        var deletedCount = await db.Users.AsNoTracking().CountAsync(u => u.OrganizationId == organizationId && u.DeletedAt != null, cancellationToken);
        var admins = await db.Users
            .AsNoTracking()
            .Where(u => u.OrganizationId == organizationId && db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == companyAdminRoleId))
            .OrderBy(u => u.Email)
            .Select(u => new { u.Id, u.Email, u.DisplayName, u.DeletedAt })
            .ToListAsync(cancellationToken);

        return new OrganizationDetail(
            org.Id,
            org.Name,
            org.RegistryId,
            org.NormalizedRegistryId,
            org.CountryCode,
            org.CreatedAt,
            org.CreatedBy,
            org.UpdatedAt,
            org.DeactivatedAt,
            org.DeactivatedBy,
            memberCount,
            deletedCount,
            [.. admins.Select(a => new CompanyAdminRecord(a.Id, a.Email ?? string.Empty, a.DisplayName, a.DeletedAt))],
            org.Plan,
            org.BusinessKitchens,
            org.BusinessExpiresAt,
            org.VatNumber);
    }

    public async Task<OrganizationWriteOutcome> SetBusinessPlanAsync(OrganizationBusinessUpdate update, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == update.OrganizationId, cancellationToken);
        if (org is null)
        {
            return OrganizationWriteOutcome.NotFound;
        }

        if (org.Plan == update.Plan && org.BusinessKitchens == update.BusinessKitchens && org.BusinessExpiresAt == update.BusinessExpiresAt)
        {
            return OrganizationWriteOutcome.Done;
        }

        org.Plan = update.Plan;
        org.BusinessKitchens = update.BusinessKitchens;
        org.BusinessExpiresAt = update.BusinessExpiresAt;
        org.UpdatedAt = update.NowUtc;
        await db.SaveChangesAsync(cancellationToken);
        return OrganizationWriteOutcome.Done;
    }

    public async Task<OrganizationWriteOutcome> CreateAsync(NewOrganization organization, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(organization);
        var normalized = OrganizationRegistryId.Normalize(organization.RegistryId);

        await using var db = new FridgeForkDbContext(options);
        if (await db.Organizations.AnyAsync(o => o.NormalizedRegistryId == normalized, cancellationToken))
        {
            return OrganizationWriteOutcome.RegistryIdTaken;
        }

        db.Organizations.Add(new Organization
        {
            Id = organization.Id,
            Name = organization.Name,
            RegistryId = organization.RegistryId,
            NormalizedRegistryId = normalized,
            CountryCode = organization.CountryCode,
            VatNumber = organization.VatNumber,
            CreatedAt = organization.NowUtc,
            CreatedBy = organization.CreatedBy,
            UpdatedAt = organization.NowUtc,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return OrganizationWriteOutcome.Done;
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            return OrganizationWriteOutcome.RegistryIdTaken;
        }
    }

    public async Task<OrganizationWriteOutcome> UpdateAsync(OrganizationUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var normalized = OrganizationRegistryId.Normalize(update.RegistryId);

        await using var db = new FridgeForkDbContext(options);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == update.OrganizationId, cancellationToken);
        if (org is null)
        {
            return OrganizationWriteOutcome.NotFound;
        }

        if (await db.Organizations.AnyAsync(o => o.Id != update.OrganizationId && o.NormalizedRegistryId == normalized, cancellationToken))
        {
            return OrganizationWriteOutcome.RegistryIdTaken;
        }

        var changed = false;
        if (org.Name != update.Name)
        {
            org.Name = update.Name;
            changed = true;
        }

        if (org.RegistryId != update.RegistryId)
        {
            org.RegistryId = update.RegistryId;
            changed = true;
        }

        if (org.NormalizedRegistryId != normalized)
        {
            org.NormalizedRegistryId = normalized;
            changed = true;
        }

        if (org.CountryCode != update.CountryCode)
        {
            org.CountryCode = update.CountryCode;
            changed = true;
        }

        if (org.VatNumber != update.VatNumber)
        {
            org.VatNumber = update.VatNumber;
            changed = true;
        }

        if (!changed)
        {
            return OrganizationWriteOutcome.Done;
        }

        org.UpdatedAt = update.NowUtc;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return OrganizationWriteOutcome.Done;
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            return OrganizationWriteOutcome.RegistryIdTaken;
        }
    }

    public async Task<OrganizationWriteOutcome> SetActiveAsync(
        Guid organizationId,
        bool active,
        Guid actorId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId, cancellationToken);
        if (org is null)
        {
            return OrganizationWriteOutcome.NotFound;
        }

        if (active)
        {
            org.DeactivatedAt = null;
            org.DeactivatedBy = null;
        }
        else if (org.DeactivatedAt is null)
        {
            org.DeactivatedAt = nowUtc;
            org.DeactivatedBy = actorId;
        }

        org.UpdatedAt = nowUtc;
        await db.SaveChangesAsync(cancellationToken);
        return OrganizationWriteOutcome.Done;
    }

    public async Task<OrganizationWriteOutcome> DeleteIfEmptyAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                    if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
                    {
                        return OrganizationWriteOutcome.NotFound;
                    }

                    if (await db.Users.AnyAsync(u => u.OrganizationId == organizationId, ct))
                    {
                        return OrganizationWriteOutcome.NotEmpty;
                    }

                    await db.Organizations.Where(o => o.Id == organizationId).ExecuteDeleteAsync(ct);
                    await transaction.CommitAsync(ct);
                    return OrganizationWriteOutcome.Done;
                },
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            return OrganizationWriteOutcome.NotEmpty;
        }
    }

    private static bool IsUniqueViolation(Exception ex) =>
        SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation;

    private static async Task<Guid> CompanyAdminRoleIdAsync(FridgeForkDbContext db, CancellationToken cancellationToken)
    {
        var ids = await db.Roles.AsNoTracking().Where(r => r.Name == Roles.CompanyAdmin).Select(r => r.Id).ToListAsync(cancellationToken);
        return ids.Count == 0 ? Guid.Empty : ids[0];
    }
}
