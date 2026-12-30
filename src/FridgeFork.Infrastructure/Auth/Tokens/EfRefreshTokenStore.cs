using System.Buffers.Text;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Auth;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Tokens;

/// <summary>
/// <see cref="IRefreshTokenStore"/> over the <c>RefreshTokens</c> table. A token is 32 random bytes (base64url, 43
/// chars); only its SHA-256 (hex) is stored. Each operation uses its own short-lived <see cref="FridgeForkDbContext"/>,
/// so it never saves (or is disturbed by) other pending changes of the request's context. Rotation, the grace issue and
/// every revocation run one at a time per user (<see cref="UnderUserLockAsync"/>), so concurrent rotations of the same
/// token can't both win and no token is issued into a session that is being revoked.
/// </summary>
public sealed class EfRefreshTokenStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider timeProvider) : IRefreshTokenStore
{
    private const int TokenBytes = 32;

    public async Task<IssuedRefreshToken> StartFamilyAsync(Guid userId, DateTime expiresAtUtc, CancellationToken cancellationToken)
    {
        var now = Now();
        var (raw, row) = NewToken(userId, Guid.NewGuid(), now, expiresAtUtc);
        await using var db = new FridgeForkDbContext(options);
        db.RefreshTokens.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return new IssuedRefreshToken(raw, row.FamilyId, row.ExpiresAt);
    }

    public async Task<RefreshTokenRecord?> FindAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        var hash = Hash(token);
        await using var db = new FridgeForkDbContext(options);
        return await db.RefreshTokens
            .AsNoTracking()
            .Where(t => t.TokenHash == hash)
            .Select(t => new RefreshTokenRecord(t.Id, t.UserId, t.FamilyId, t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.RevokedAt, t.ReplacedById))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IssuedRefreshToken?> RotateAsync(RefreshTokenRecord current, DateTime expiresAtUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);
        return await UnderUserLockAsync<IssuedRefreshToken?>(
            current.UserId,
            async (db, ct) =>
            {
                var live = await LiveTokensAsync(db, current.FamilyId, ct);
                if (!live.Contains(current.Id))
                {
                    return null;
                }

                var now = Now();
                var (raw, row) = NewToken(current.UserId, current.FamilyId, now, expiresAtUtc);
                await db.RefreshTokens
                    .Where(t => t.Id == current.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(t => t.ReplacedById, row.Id).SetProperty(t => t.LastUsedAt, now), ct);

                // Siblings from a grace use lose: replaced without LastUsedAt, so they never get grace themselves.
                var siblings = live.Where(id => id != current.Id).ToArray();
                if (siblings.Length > 0)
                {
                    await db.RefreshTokens
                        .Where(t => siblings.Contains(t.Id))
                        .ExecuteUpdateAsync(set => set.SetProperty(t => t.ReplacedById, row.Id), ct);
                }

                db.RefreshTokens.Add(row);
                await db.SaveChangesAsync(ct);
                return new IssuedRefreshToken(raw, row.FamilyId, row.ExpiresAt);
            },
            cancellationToken);
    }

    public async Task<IssuedRefreshToken?> IssueSiblingAsync(
        RefreshTokenRecord replaced, TimeSpan grace, DateTime expiresAtUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        if (grace <= TimeSpan.Zero)
        {
            return null;
        }

        return await UnderUserLockAsync<IssuedRefreshToken?>(
            replaced.UserId,
            async (db, ct) =>
            {
                var now = Now();
                var replacedSince = now - grace;
                var successorId = await db.RefreshTokens
                    .Where(t => t.Id == replaced.Id && t.RevokedAt == null && t.ExpiresAt > now && t.LastUsedAt >= replacedSince)
                    .Select(t => t.ReplacedById)
                    .FirstOrDefaultAsync(ct);
                if (successorId is not { } successor || !(await LiveTokensAsync(db, replaced.FamilyId, ct)).Contains(successor))
                {
                    return null;
                }

                var (raw, row) = NewToken(replaced.UserId, replaced.FamilyId, now, expiresAtUtc);
                db.RefreshTokens.Add(row);
                await db.SaveChangesAsync(ct);
                return new IssuedRefreshToken(raw, row.FamilyId, row.ExpiresAt);
            },
            cancellationToken);
    }

    public async Task RevokeFamilyAsync(Guid familyId, CancellationToken cancellationToken)
    {
        Guid? owner;
        await using (var db = new FridgeForkDbContext(options))
        {
            // A family never changes its owner, so this needs no lock.
            owner = await db.RefreshTokens.Where(t => t.FamilyId == familyId).Select(t => (Guid?)t.UserId).FirstOrDefaultAsync(cancellationToken);
        }

        if (owner is { } userId)
        {
            await RevokeAsync(userId, t => t.FamilyId == familyId, cancellationToken);
        }
    }

    public Task<IReadOnlyList<Guid>> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        RevokeAsync(userId, t => t.UserId == userId, cancellationToken);

    public Task<IReadOnlyList<Guid>> RevokeOtherSessionsAsync(Guid userId, Guid? keepFamilyId, CancellationToken cancellationToken) =>
        keepFamilyId is { } keep
            ? RevokeAsync(userId, t => t.UserId == userId && t.FamilyId != keep, cancellationToken)
            : RevokeAllForUserAsync(userId, cancellationToken);

    public async Task<DateTime?> GetSessionStartAsync(Guid familyId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.RefreshTokens
            .AsNoTracking()
            .Where(t => t.FamilyId == familyId)
            .MinAsync(t => (DateTime?)t.CreatedAt, cancellationToken);
    }

    /// <summary>Revokes the user's not yet revoked tokens that match, and returns their families.</summary>
    private Task<IReadOnlyList<Guid>> RevokeAsync(
        Guid userId, Expression<Func<RefreshToken, bool>> which, CancellationToken cancellationToken) =>
        UnderUserLockAsync<IReadOnlyList<Guid>>(
            userId,
            async (db, ct) =>
            {
                var now = Now();
                var tokens = db.RefreshTokens.Where(which).Where(t => t.RevokedAt == null);
                var families = await tokens.Select(t => t.FamilyId).Distinct().ToListAsync(ct);
                await tokens.ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), ct);
                return families;
            },
            cancellationToken);

    /// <summary>
    /// Runs <paramref name="action"/> in a transaction whose first statement locks the user's <c>AspNetUsers</c> row
    /// (<see cref="UserFridgeStore.LockUserAsync"/>), so everything the action reads about the user's tokens is current and
    /// stays so. Not a range lock on the family's own keys: token ids are random, so a rotation can insert a key before the
    /// one others wait for, and they deadlock. The execution strategy may run the action again after a transient failure.
    /// </summary>
    private async Task<T> UnderUserLockAsync<T>(
        Guid userId, Func<FridgeForkDbContext, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await UserFridgeStore.LockUserAsync(db, userId, ct);
                var result = await action(db, ct);
                await transaction.CommitAsync(ct);
                return result;
            },
            cancellationToken);
    }

    /// <summary>The family's live tokens: neither replaced nor revoked. More than one only after a grace use.</summary>
    private static Task<List<Guid>> LiveTokensAsync(FridgeForkDbContext db, Guid familyId, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.ReplacedById == null && t.RevokedAt == null)
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

    /// <summary>Lower-case hex SHA-256 of the raw token (64 chars).</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    private static (string Raw, RefreshToken Row) NewToken(Guid userId, Guid familyId, DateTime now, DateTime expires)
    {
        var raw = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        return (raw, new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(raw),
            CreatedAt = now,
            ExpiresAt = expires,
        });
    }
}
