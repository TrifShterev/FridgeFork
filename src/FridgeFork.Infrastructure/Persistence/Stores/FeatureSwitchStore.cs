using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Domain.Features;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Feature switches and company overrides (see <see cref="IFeatureSwitchStore"/>).</summary>
public sealed class FeatureSwitchStore(DbContextOptions<FridgeForkDbContext> options) : IFeatureSwitchStore
{
    public async Task<bool?> GetGlobalAsync(string key, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.FeatureSwitches.AsNoTracking().Where(f => f.Key == key)
            .Select(f => (bool?)f.Enabled).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<FeatureSwitchRecord?> GetGlobalRecordAsync(string key, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.FeatureSwitches.AsNoTracking().Where(f => f.Key == key)
            .Select(f => new FeatureSwitchRecord(f.Key, f.Enabled, f.UpdatedAt)).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SetGlobalAsync(string key, bool enabled, Guid actorId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var row = await db.FeatureSwitches.FirstOrDefaultAsync(f => f.Key == key, cancellationToken);
        if (row is null)
        {
            row = new FeatureSwitch { Key = key };
            db.FeatureSwitches.Add(row);
        }

        row.Enabled = enabled;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedBy = actorId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool?> GetOrganizationOverrideAsync(Guid organizationId, string key, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.OrganizationFeatureOverrides.AsNoTracking()
            .Where(o => o.OrganizationId == organizationId && o.FeatureKey == key)
            .Select(o => (bool?)o.Enabled).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OrganizationFeatureOverrideRecord>> ListOrganizationOverridesAsync(string key, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await (from o in db.OrganizationFeatureOverrides.AsNoTracking()
                          join g in db.Organizations.AsNoTracking() on o.OrganizationId equals g.Id
                          where o.FeatureKey == key
                          orderby g.Name, g.Id
                          select new { g.Id, g.Name, o.Enabled, o.UpdatedAt, Deactivated = g.DeactivatedAt != null })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new OrganizationFeatureOverrideRecord(r.Id, r.Name, r.Enabled, r.UpdatedAt, r.Deactivated)).ToList();
    }

    public async Task<bool> SetOrganizationOverrideAsync(Guid organizationId, string key, bool? enabled, Guid actorId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (!await db.Organizations.AsNoTracking().AnyAsync(o => o.Id == organizationId, cancellationToken))
        {
            return false;
        }

        var row = await db.OrganizationFeatureOverrides
            .FirstOrDefaultAsync(o => o.OrganizationId == organizationId && o.FeatureKey == key, cancellationToken);
        if (enabled is null)
        {
            if (row is not null)
            {
                db.OrganizationFeatureOverrides.Remove(row);
                await db.SaveChangesAsync(cancellationToken);
            }

            return true;
        }

        if (row is null)
        {
            row = new OrganizationFeatureOverride { OrganizationId = organizationId, FeatureKey = key };
            db.OrganizationFeatureOverrides.Add(row);
        }

        row.Enabled = enabled.Value;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedBy = actorId;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
