using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The spin ledger. <c>ReserveAsync</c> runs in one transaction whose first statement locks the user's <c>AspNetUsers</c> row
/// (<c>UserFridgeStore.LockUserAsync</c>), so parallel spins of one user queue up, also for a user with no rows yet, and
/// cannot both pass a limit of N when N - 1 are used. It runs through the execution strategy, which repeats the whole unit on a transient failure. All values are SQL
/// parameters.
/// </summary>
public sealed class SpinUsageStore(DbContextOptions<FridgeForkDbContext> options) : ISpinUsageStore
{
    private const int PurgeBatchSize = 5000;

    public async Task<SpinReservation> ReserveAsync(
        Guid userId,
        SpinKind kind,
        byte[] queryKey,
        int round,
        int? limit,
        DateTime nowUtc,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queryKey);
        if (queryKey.Length != 32)
        {
            throw new ArgumentException("The query key must be a SHA-256 hash (32 bytes).", nameof(queryKey));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(round, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(round, byte.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);

        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            ct => ReserveOnceAsync(db, userId, KindText(kind), queryKey, (byte)round, limit, nowUtc, nowUtc - window, ct),
            cancellationToken);
    }

    public async Task<SpinUsage> GetUsageAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.SpinUses
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.At >= sinceUtc)
            .GroupBy(s => s.Kind)
            .Select(g => new { Kind = g.Key, Count = g.Count(), Oldest = g.Min(s => s.At) })
            .ToListAsync(cancellationToken);

        SpinKindUsage Of(string kind) =>
            rows.FirstOrDefault(r => r.Kind == kind) is { } row ? new SpinKindUsage(row.Count, row.Oldest) : SpinKindUsage.None;

        return new SpinUsage(Of(SpinUse.RecipeKind), Of(SpinUse.MenuKind));
    }

    public async Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var total = 0;
        while (true)
        {
            var deleted = await db.Database.ExecuteSqlAsync(
                $"DELETE TOP ({PurgeBatchSize}) FROM SpinUses WHERE At < {cutoffUtc}",
                cancellationToken);
            total += deleted;
            if (deleted < PurgeBatchSize)
            {
                return total;
            }
        }
    }

    private static async Task<SpinReservation> ReserveOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        string kind,
        byte[] queryKey,
        byte round,
        int? limit,
        DateTime nowUtc,
        DateTime windowStart,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Serialise on the user's row first (as the saved-items store does): a range lock on an empty SpinUses key range
        // deadlocks when parallel first spins of one user insert at once.
        await UserFridgeStore.LockUserAsync(db, userId, cancellationToken);

        var inWindow = db.SpinUses.AsNoTracking().Where(s => s.UserId == userId && s.Kind == kind && s.At >= windowStart);
        var usage = await inWindow
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(s => s.At) })
            .FirstOrDefaultAsync(cancellationToken);
        var used = usage?.Count ?? 0;
        DateTime? oldest = usage?.Oldest;

        var alreadyCharged = await inWindow.AnyAsync(s => s.QueryKey == queryKey && s.Round == round, cancellationToken);
        if (alreadyCharged)
        {
            await transaction.CommitAsync(cancellationToken);
            return new SpinReservation(SpinReserveOutcome.AlreadyCharged, used, oldest);
        }

        if (limit is { } cap && used >= cap)
        {
            await transaction.CommitAsync(cancellationToken);
            return new SpinReservation(SpinReserveOutcome.QuotaExceeded, used, oldest);
        }

        db.SpinUses.Add(new SpinUse { UserId = userId, Kind = kind, QueryKey = queryKey, Round = round, At = nowUtc });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SpinReservation(SpinReserveOutcome.Charged, used + 1, oldest ?? nowUtc);
    }

    private static string KindText(SpinKind kind) => kind switch
    {
        SpinKind.Recipe => SpinUse.RecipeKind,
        SpinKind.Menu => SpinUse.MenuKind,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown spin kind."),
    };
}
