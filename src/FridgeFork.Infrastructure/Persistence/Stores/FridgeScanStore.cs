using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Fridge;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// SnapMyFridge scan ledger and the transactional confirm into the fridge. Each call runs on a private context.
/// Writes that need mutual exclusion first lock the user's <c>AspNetUsers</c> row with <c>UPDLOCK, HOLDLOCK</c> (one fixed
/// lock order, shared with <see cref="UserFridgeStore"/>, which also serialises a user with no rows yet) and run through the execution strategy, which repeats the whole unit on a
/// transient failure. Confirm shares the fridge merge with <see cref="UserFridgeStore"/>. All values are SQL parameters.
/// </summary>
public sealed class FridgeScanStore(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IFridgeScanStore
{
    private const int PurgeBatchSize = 1000;

    public async Task<ScanReservation> ReserveAsync(ScanReservationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(ct => ReserveOnceAsync(db, request, ct), cancellationToken);
    }

    public async Task<bool> CompleteAsync(
        Guid scanId,
        ScanCompletion completion,
        int poorPhotoAllowance,
        DateTime windowStartUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completion);
        await using var db = new FridgeForkDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(
                ct => CompleteOnceAsync(db, scanId, completion, poorPhotoAllowance, windowStartUtc, ct),
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            throw new EntityNotFoundException("Product", "unknown");
        }
    }

    public async Task FailAsync(Guid scanId, string failureCode, int latencyMs, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        var code = failureCode.Length > 40 ? failureCode[..40] : failureCode;
        await using var db = new FridgeForkDbContext(options);
        await db.FridgeScans
            .Where(s => s.Id == scanId && s.Status == FridgeScanStatus.Processing)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(s => s.Status, FridgeScanStatus.Failed)
                    .SetProperty(s => s.FailureCode, code)
                    .SetProperty(s => s.LatencyMs, latencyMs)
                    .SetProperty(s => s.CountsTowardQuota, false),
                cancellationToken);
    }

    public async Task<FridgeScanRecord?> GetAsync(Guid userId, Guid scanId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var scan = await db.FridgeScans
            .AsNoTracking()
            .Include(s => s.Detections)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == scanId && s.UserId == userId, cancellationToken);
        return scan is null ? null : ToRecord(scan);
    }

    public async Task<FridgeScanPage> ListAsync(Guid userId, int skip, int take, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        await using var db = new FridgeForkDbContext(options);

        var listed = db.FridgeScans.AsNoTracking().Where(s =>
            s.UserId == userId
            && (s.Status == FridgeScanStatus.Completed
                || s.Status == FridgeScanStatus.Confirmed
                || s.Status == FridgeScanStatus.Discarded));

        var total = await listed.CountAsync(cancellationToken);
        var items = await listed
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .Skip(skip)
            .Take(take)
            .Select(s => new FridgeScanSummary(
                s.Id,
                s.CreatedAt,
                s.Status,
                s.ImageQuality,
                s.Detections.Count,
                s.Detections.Count(d => d.Outcome == DetectionOutcome.Accepted || d.Outcome == DetectionOutcome.Edited),
                s.ConfirmedAt))
            .ToListAsync(cancellationToken);
        return new FridgeScanPage(items, total);
    }

    public async Task<ScanUsage> GetUsageAsync(
        Guid userId,
        DateTime windowStartUtc,
        DateTime staleProcessingBeforeUtc,
        CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var (used, oldest) = await CountQuotaAsync(db, userId, windowStartUtc, staleProcessingBeforeUtc, cancellationToken);
        var poor = await CountPoorLetOffAsync(db, userId, windowStartUtc, cancellationToken);
        return new ScanUsage(used, poor, oldest);
    }

    public async Task<ConfirmScanOutcome> ConfirmAsync(
        Guid userId,
        Guid scanId,
        ScanConfirmation confirmation,
        int fridgeLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentOutOfRangeException.ThrowIfNegative(fridgeLimit);
        var products = new HashSet<Guid>();
        if (confirmation.Additions.Any(a => !products.Add(a.ProductId)))
        {
            throw new ArgumentException("A product is added twice in one call.", nameof(confirmation));
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                ct => ConfirmOnceAsync(db, userId, scanId, confirmation, fridgeLimit, now, ct),
                cancellationToken);
        }
        catch (Exception ex) when (SqlErrors.Number(ex) is SqlErrors.ForeignKeyViolation)
        {
            var message = (ex.InnerException ?? ex).Message;
            throw message.Contains("_AspNetUsers_", StringComparison.Ordinal)
                ? new EntityNotFoundException("User", "current")
                : new EntityNotFoundException("Product", "unknown");
        }
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid scanId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        // Detections go with the scan through the database cascade; fridge items are never touched.
        return await db.FridgeScans
            .Where(s => s.Id == scanId && s.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<int> CountSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        return await db.FridgeScans.AsNoTracking().CountAsync(s => s.CreatedAt >= sinceUtc, cancellationToken);
    }

    public async Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var total = 0;
        while (true)
        {
            var ids = await db.FridgeScans
                .AsNoTracking()
                .Where(s => s.CreatedAt < cutoffUtc)
                .OrderBy(s => s.CreatedAt)
                .Select(s => s.Id)
                .Take(PurgeBatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                return total;
            }

            total += await db.FridgeScans.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    public async Task<FridgeScanStats> GetStatsAsync(DateTime sinceUtc, int topUnmatched, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topUnmatched, 1);
        await using var db = new FridgeForkDbContext(options);

        var scans = await db.FridgeScans
            .AsNoTracking()
            .Where(s => s.CreatedAt >= sinceUtc)
            .Select(s => new
            {
                s.CreatedAt,
                s.Status,
                s.FromFallback,
                s.ImageQuality,
                s.CostUsd,
                s.LatencyMs,
                DetectionCount = s.Detections.Count,
            })
            .ToListAsync(cancellationToken);

        var decided = await db.FridgeScans
            .AsNoTracking()
            .Where(s => s.CreatedAt >= sinceUtc && s.Status == FridgeScanStatus.Confirmed)
            .SelectMany(s => s.Detections, (s, d) => new { s.CreatedAt, d.Review, d.Outcome })
            .ToListAsync(cancellationToken);

        var decidedByDay = decided.ToLookup(d => DateOnly.FromDateTime(d.CreatedAt));

        var days = scans
            .GroupBy(s => DateOnly.FromDateTime(s.CreatedAt))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var answered = g.Where(s => s.Status is FridgeScanStatus.Completed or FridgeScanStatus.Confirmed).ToList();
                var shown = decidedByDay[g.Key].ToList();
                return new FridgeScanDayStats(
                    Day: g.Key,
                    Scans: g.Count(),
                    Failed: g.Count(s => s.Status == FridgeScanStatus.Failed),
                    FromFallback: g.Count(s => s.FromFallback),
                    PoorPhotos: answered.Count(s => s.DetectionCount == 0 && s.ImageQuality != ScanImageQuality.None),
                    Confirmed: g.Count(s => s.Status == FridgeScanStatus.Confirmed),
                    CostUsd: g.Sum(s => s.CostUsd ?? 0m),
                    AverageLatencyMs: answered.Count == 0
                        ? 0
                        : (int)Math.Round(answered.Average(s => s.LatencyMs), MidpointRounding.AwayFromZero),
                    Detections: shown.Count,
                    Accepted: shown.Count(d => d.Outcome == DetectionOutcome.Accepted),
                    Edited: shown.Count(d => d.Outcome == DetectionOutcome.Edited),
                    Rejected: shown.Count(d => d.Outcome == DetectionOutcome.Rejected),
                    ReadyShown: shown.Count(d => d.Review == DetectionReview.Ready),
                    ReadyAccepted: shown.Count(d => d.Review == DetectionReview.Ready && d.Outcome == DetectionOutcome.Accepted));
            })
            .ToList();

        var top = await db.FridgeScans
            .AsNoTracking()
            .Where(s => s.CreatedAt >= sinceUtc)
            .SelectMany(s => s.Detections)
            .Where(d => d.MatchKind == DetectionMatchKind.None)
            .GroupBy(d => d.Label.ToLower())
            .Select(g => new { Label = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Label)
            .Take(topUnmatched)
            .ToListAsync(cancellationToken);

        return new FridgeScanStats(days, [.. top.Select(x => new UnmatchedLabelCount(x.Label, x.Count))]);
    }

    // ----- units of work -----

    private static async Task<ScanReservation> ReserveOnceAsync(
        FridgeForkDbContext db,
        ScanReservationRequest request,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var userId = request.UserId;
        await LockUserScansAsync(db, userId, cancellationToken);

        // 1. Same Idempotency-Key.
        if (request.ClientKey is { } clientKey)
        {
            var keyed = await db.FridgeScans
                .Include(s => s.Detections)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.ClientKey == clientKey, cancellationToken);
            if (keyed is not null)
            {
                if (keyed.Status != FridgeScanStatus.Failed)
                {
                    return ScanReservation.Reused(ToRecord(keyed));
                }

                keyed.ClientKey = null;
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
            }
        }

        // 2. Same photo.
        var sha = request.ImageSha256;
        var duplicate = await db.FridgeScans
            .AsNoTracking()
            .Include(s => s.Detections)
            .Where(s => s.UserId == userId
                && s.ImageSha256 == sha
                && s.CreatedAt >= request.DuplicateSinceUtc
                && (s.Status == FridgeScanStatus.Completed
                    || s.Status == FridgeScanStatus.Confirmed
                    || (s.Status == FridgeScanStatus.Processing && s.CreatedAt >= request.StaleProcessingBeforeUtc)))
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .AsSplitQuery()
            .FirstOrDefaultAsync(cancellationToken);
        if (duplicate is not null)
        {
            await transaction.CommitAsync(cancellationToken); // keeps the nulled key of a failed scan, if any
            return ScanReservation.Reused(ToRecord(duplicate));
        }

        // 3. Daily quota.
        var used = 0;
        if (request.DailyLimit is { } limit)
        {
            DateTime? oldest;
            (used, oldest) = await CountQuotaAsync(db, userId, request.WindowStartUtc, request.StaleProcessingBeforeUtc, cancellationToken);
            if (used >= limit)
            {
                await transaction.CommitAsync(cancellationToken); // keeps the nulled key of a failed scan, if any
                return ScanReservation.OverQuota(used, oldest);
            }
        }

        // 4. Insert.
        var scan = new FridgeScan
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            CreatedAt = request.NowUtc,
            Status = FridgeScanStatus.Processing,
            ImageSha256 = request.ImageSha256,
            ImageWidth = request.ImageWidth,
            ImageHeight = request.ImageHeight,
            ImageQuality = ScanImageQuality.None,
            ClientKey = request.ClientKey,
            CountsTowardQuota = true,
        };
        db.FridgeScans.Add(scan);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ScanReservation.Reserved(scan.Id, request.DailyLimit is null ? 0 : used + 1);
    }

    private static async Task<bool> CompleteOnceAsync(
        FridgeForkDbContext db,
        Guid scanId,
        ScanCompletion completion,
        int poorPhotoAllowance,
        DateTime windowStartUtc,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var scan = await db.FridgeScans.FirstOrDefaultAsync(s => s.Id == scanId, cancellationToken);
        if (scan is null || scan.Status != FridgeScanStatus.Processing)
        {
            throw new EntityNotFoundException("FridgeScan", scanId.ToString());
        }

        var countsTowardQuota = true;
        if (completion.IsPoorPhoto)
        {
            // Same lock as ReserveAsync, then re-read the scan's state under it.
            await LockUserScansAsync(db, scan.UserId, cancellationToken);
            await db.Entry(scan).ReloadAsync(cancellationToken);
            if (scan.Status != FridgeScanStatus.Processing)
            {
                throw new EntityNotFoundException("FridgeScan", scanId.ToString());
            }

            var letOff = await CountPoorLetOffAsync(db, scan.UserId, windowStartUtc, cancellationToken);
            countsTowardQuota = letOff >= poorPhotoAllowance;
        }

        scan.Status = FridgeScanStatus.Completed;
        scan.ImageQuality = completion.ImageQuality;
        scan.Model = completion.Model;
        scan.FromFallback = completion.FromFallback;
        scan.PromptTokens = completion.PromptTokens;
        scan.CompletionTokens = completion.CompletionTokens;
        scan.CostUsd = completion.CostUsd;
        scan.LatencyMs = completion.LatencyMs;
        scan.CountsTowardQuota = countsTowardQuota;

        foreach (var d in completion.Detections)
        {
            db.FridgeScanDetections.Add(new FridgeScanDetection
            {
                Id = d.Id,
                ScanId = scan.Id,
                Position = d.Position,
                Label = d.Label,
                Category = d.Category,
                Confidence = d.Confidence,
                Evidence = d.Evidence,
                VisibleCount = d.VisibleCount,
                MatchKind = d.MatchKind,
                ProductId = d.ProductId,
                AlternativeProductIds = [.. d.AlternativeProductIds],
                Review = d.Review,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return countsTowardQuota;
    }

    private static async Task<ConfirmScanOutcome> ConfirmOnceAsync(
        FridgeForkDbContext db,
        Guid userId,
        Guid scanId,
        ScanConfirmation confirmation,
        int fridgeLimit,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The user lock first (same order as reserve, poor-photo complete and the fridge add), then the scan row;
        // a concurrent confirm waits here and then sees Confirmed.
        await LockUserScansAsync(db, userId, cancellationToken);
        var locked = await db.Database
            .SqlQuery<Guid>($"SELECT Id AS [Value] FROM FridgeScans WITH (UPDLOCK, ROWLOCK) WHERE Id = {scanId} AND UserId = {userId}")
            .ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return ConfirmScanOutcome.Of(ConfirmScanStatus.NotFound);
        }

        var scan = await db.FridgeScans
            .Include(s => s.Detections)
            .FirstAsync(s => s.Id == scanId && s.UserId == userId, cancellationToken);
        if (scan.Status == FridgeScanStatus.Confirmed)
        {
            return ConfirmScanOutcome.Of(ConfirmScanStatus.AlreadyConfirmed);
        }

        if (scan.Status != FridgeScanStatus.Completed)
        {
            return ConfirmScanOutcome.Of(ConfirmScanStatus.NotConfirmable);
        }

        var fridgeId = await FridgeRows.EnsureActiveAsync(db, userId, now, cancellationToken);
        var fridge = await UserFridgeStore.ApplyAdditionsAsync(
            db, fridgeId, confirmation.Additions, fridgeLimit, FridgeMergeMode.Replace, now, cancellationToken);
        if (fridge.LimitReached)
        {
            // Nothing was written; leaving without commit rolls the transaction back.
            return new ConfirmScanOutcome(ConfirmScanStatus.FridgeFull, 0, 0, 0, fridge.TotalCount);
        }

        var byId = scan.Detections.ToDictionary(d => d.Id);
        foreach (var decision in confirmation.Decisions)
        {
            if (byId.TryGetValue(decision.DetectionId, out var detection))
            {
                detection.Outcome = decision.Outcome;
                detection.FinalProductId = decision.FinalProductId;
            }
        }

        scan.Status = FridgeScanStatus.Confirmed;
        scan.ConfirmedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ConfirmScanOutcome(ConfirmScanStatus.Confirmed, fridge.Added, fridge.Updated, fridge.Unchanged, fridge.TotalCount);
    }

    // ----- helpers -----

    // Every per-user critical section starts here: one fixed first lock (the user's row), so concurrent callers queue
    // instead of taking scan and fridge ranges in different orders (which deadlocked under parallel reserves).
    private static Task LockUserScansAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken) =>
        UserFridgeStore.LockUserAsync(db, userId, cancellationToken);

    // The counted scans of the rolling window: how many, and the oldest CreatedAt (null when none).
    private static async Task<(int Used, DateTime? Oldest)> CountQuotaAsync(
        FridgeForkDbContext db,
        Guid userId,
        DateTime windowStartUtc,
        DateTime staleProcessingBeforeUtc,
        CancellationToken cancellationToken)
    {
        var counted = await db.FridgeScans
            .AsNoTracking()
            .Where(s => s.UserId == userId
                && s.CountsTowardQuota
                && s.CreatedAt >= windowStartUtc
                && !(s.Status == FridgeScanStatus.Processing && s.CreatedAt < staleProcessingBeforeUtc))
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(s => s.CreatedAt) })
            .FirstOrDefaultAsync(cancellationToken);
        return counted is null ? (0, null) : (counted.Count, counted.Oldest);
    }

    private static Task<int> CountPoorLetOffAsync(
        FridgeForkDbContext db,
        Guid userId,
        DateTime windowStartUtc,
        CancellationToken cancellationToken) =>
        db.FridgeScans.AsNoTracking().CountAsync(
            s => s.UserId == userId
                && s.CreatedAt >= windowStartUtc
                && (s.Status == FridgeScanStatus.Completed || s.Status == FridgeScanStatus.Confirmed)
                && !s.CountsTowardQuota
                && s.ImageQuality != ScanImageQuality.None,
            cancellationToken);

    private static FridgeScanRecord ToRecord(FridgeScan scan) =>
        new(
            scan.Id,
            scan.UserId,
            scan.CreatedAt,
            scan.Status,
            scan.ImageQuality,
            scan.CountsTowardQuota,
            scan.ConfirmedAt,
            [.. scan.Detections.OrderBy(d => d.Position).Select(d => new ScanDetectionRecord(
                d.Id,
                d.Position,
                d.Label,
                d.Category,
                d.Confidence,
                d.Evidence,
                d.VisibleCount,
                d.MatchKind,
                d.ProductId,
                [.. d.AlternativeProductIds],
                d.Review,
                d.Outcome,
                d.FinalProductId))]);
}
