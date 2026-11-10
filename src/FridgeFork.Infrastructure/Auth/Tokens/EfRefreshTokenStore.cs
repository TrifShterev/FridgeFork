using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Tokens;

/// <summary>
/// <see cref="IRefreshTokenStore"/> over the <c>RefreshTokens</c> table. A token is 32 random bytes (base64url, 43
/// chars); only its SHA-256 (hex) is stored. Each operation uses its own short-lived <see cref="FridgeForkDbContext"/>,
/// so it never saves (or is disturbed by) other pending changes of the request's context. Writes are set-based
/// (<c>ExecuteUpdate</c>), so concurrent rotations of the same token can't both win.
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
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(
            (Db: db, Current: current, Expires: expiresAtUtc),
            async (_, state, ct) =>
            {
                state.Db.ChangeTracker.Clear();
                var now = Now();
                var (raw, row) = NewToken(state.Current.UserId, state.Current.FamilyId, now, state.Expires);

                await using var transaction = await state.Db.Database.BeginTransactionAsync(ct);

                // Claim the old token: only one request can turn an unreplaced, unrevoked row into a replaced one.
                var claimed = await state.Db.RefreshTokens
                    .Where(t => t.Id == state.Current.Id && t.ReplacedById == null && t.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(t => t.ReplacedById, row.Id).SetProperty(t => t.LastUsedAt, now), ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct);
                    return null;
                }

                state.Db.RefreshTokens.Add(row);
                await state.Db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new IssuedRefreshToken(raw, row.FamilyId, row.ExpiresAt);
            },
            verifySucceeded: null,
            cancellationToken);
    }

    public async Task RevokeFamilyAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var now = Now();
        await using var db = new FridgeForkDbContext(options);
        await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = Now();
        await using var db = new FridgeForkDbContext(options);
        var families = await db.RefreshTokens
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .Select(t => t.FamilyId)
            .Distinct()
            .ToListAsync(cancellationToken);
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
        return families;
    }

    public async Task<IReadOnlyList<Guid>> RevokeOtherSessionsAsync(Guid userId, Guid? keepFamilyId, CancellationToken cancellationToken)
    {
        if (keepFamilyId is not { } keep)
        {
            return await RevokeAllForUserAsync(userId, cancellationToken);
        }

        var now = Now();
        await using var db = new FridgeForkDbContext(options);
        var families = await db.RefreshTokens
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.FamilyId != keep)
            .Select(t => t.FamilyId)
            .Distinct()
            .ToListAsync(cancellationToken);
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.FamilyId != keep)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
        return families;
    }

    public async Task<DateTime?> GetSessionStartAsync(Guid familyId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.RefreshTokens
            .AsNoTracking()
            .Where(t => t.FamilyId == familyId)
            .MinAsync(t => (DateTime?)t.CreatedAt, cancellationToken);
    }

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
