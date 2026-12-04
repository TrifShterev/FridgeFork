using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Access grants of restricted retailers (see <see cref="IRetailerGrantStore"/>).</summary>
public sealed class RetailerGrantStore(DbContextOptions<FridgeForkDbContext> options) : IRetailerGrantStore
{
    public async Task<IReadOnlyList<RetailerGrantRecord>> ListAsync(Guid retailerId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        // Order on the entity, before the constructor projection (EF cannot translate ordering over it).
        return await Projected(db, db.RetailerAccessGrants.AsNoTracking().Where(g => g.RetailerId == retailerId)
                .OrderByDescending(g => g.GrantedAt).ThenBy(g => g.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<RetailerGrantOutcome> AddAsync(NewRetailerGrant grant, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        if (!await db.Retailers.AsNoTracking().AnyAsync(r => r.Id == grant.RetailerId, cancellationToken))
        {
            return RetailerGrantOutcome.RetailerNotFound;
        }

        db.RetailerAccessGrants.Add(new RetailerAccessGrant
        {
            Id = grant.Id,
            RetailerId = grant.RetailerId,
            UserId = grant.UserId,
            OrganizationId = grant.OrganizationId,
            GrantedAt = grant.GrantedAt,
            GrantedByUserId = grant.GrantedByUserId,
            Note = grant.Note,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return RetailerGrantOutcome.Done;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation)
        {
            return RetailerGrantOutcome.Duplicate;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            // The retailer was checked above; a later race on it is reported the same way.
            var message = (ex.InnerException ?? ex).Message;
            return message.Contains("Retailers", StringComparison.Ordinal)
                ? RetailerGrantOutcome.RetailerNotFound
                : RetailerGrantOutcome.TargetNotFound;
        }
    }

    public async Task<RetailerGrantRecord?> RemoveAsync(Guid retailerId, Guid grantId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var record = await Projected(db, db.RetailerAccessGrants.AsNoTracking().Where(g => g.Id == grantId && g.RetailerId == retailerId))
            .FirstOrDefaultAsync(cancellationToken);
        if (record is null)
        {
            return null;
        }

        var removed = await db.RetailerAccessGrants
            .Where(g => g.Id == grantId && g.RetailerId == retailerId)
            .ExecuteDeleteAsync(cancellationToken);
        return removed > 0 ? record : null;
    }

    private static IQueryable<RetailerGrantRecord> Projected(FridgeForkDbContext db, IQueryable<RetailerAccessGrant> grants) =>
        grants.Select(g => new RetailerGrantRecord(
            g.Id,
            g.RetailerId,
            g.UserId,
            db.Users.Where(u => u.Id == g.UserId).Select(u => u.Email).FirstOrDefault(),
            g.OrganizationId,
            db.Organizations.Where(o => o.Id == g.OrganizationId).Select(o => o.Name).FirstOrDefault(),
            g.GrantedAt,
            g.GrantedByUserId,
            g.Note));
}

/// <summary>The remembered retailer per user and country (see <see cref="IUserShoppingPreferenceStore"/>).</summary>
public sealed class UserShoppingPreferenceStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time)
    : IUserShoppingPreferenceStore
{
    public async Task<Guid?> GetRetailerIdAsync(Guid userId, string countryCode, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.UserShoppingPreferences.AsNoTracking()
            .Where(p => p.UserId == userId && p.CountryCode == countryCode)
            .Select(p => (Guid?)p.RetailerId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SetAsync(Guid userId, string countryCode, Guid retailerId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var now = time.GetUtcNow().UtcDateTime;
        try
        {
            // Update-then-insert (no MERGE, which deadlocks on concurrent first writes); a key violation from a
            // concurrent insert is retried as an update, so the last write wins and there is one row per key.
            for (var attempt = 1; ; attempt++)
            {
                var updated = await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE [UserShoppingPreferences] SET [RetailerId] = {retailerId}, [UpdatedAt] = {now}
                    WHERE [UserId] = {userId} AND [CountryCode] = {countryCode}
                    """,
                    cancellationToken);
                if (updated > 0)
                {
                    return;
                }

                try
                {
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        INSERT INTO [UserShoppingPreferences] ([UserId], [CountryCode], [RetailerId], [UpdatedAt])
                        VALUES ({userId}, {countryCode}, {retailerId}, {now})
                        """,
                        cancellationToken);
                    return;
                }
                catch (Exception ex) when (attempt < 3
                    && SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation or 1205)
                {
                    // A concurrent insert won (or was a deadlock victim): loop and update its row instead.
                }
            }
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            var message = (ex.InnerException ?? ex).Message;
            throw message.Contains("AspNetUsers", StringComparison.Ordinal)
                ? new EntityNotFoundException("User", "current")
                : new EntityNotFoundException("Retailer", retailerId.ToString());
        }
    }
}
