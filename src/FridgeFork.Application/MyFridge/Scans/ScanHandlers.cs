using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.Matching;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Domain.Users;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.MyFridge.Scans;

/// <summary>
/// Use case: scan one fridge photo (<c>POST /me/fridge/scans</c>). Pro and above (<see cref="SnapFridgeAccess"/>).
/// <list type="number">
/// <item>The upload is checked and re-encoded in memory (<see cref="IScanPhotoProcessor"/>): over 5 MB 413, not a JPEG / PNG /
/// WebP 415, unreadable 400 <c>invalid-image</c>; none of these use quota or reach the AI.</item>
/// <item>The monthly cap of all users: 503 <c>scan-unavailable</c> when reached.</item>
/// <item>The store reserves atomically: the same <c>Idempotency-Key</c> or the same photo within 24 hours returns the earlier
/// scan (no AI call, no quota); a used-up daily limit answers 429 <c>scan-quota-exceeded</c>.</item>
/// <item>The photo goes to <see cref="Vision.IFridgeVisionService"/> once (it handles the fallback). Failure: the scan is
/// marked Failed (no quota used) and the answer is 503 <c>scan-unavailable</c>.</item>
/// <item>Items are resolved against the catalogue, merged per product, given a review state, and stored. The fridge is not
/// touched: nothing is added until the user confirms.</item>
/// </list>
/// The photo is never stored or logged; only its SHA-256 is kept.
/// </summary>
public sealed partial class ScanFridgePhotoHandler(
    IScanPhotoProcessor processor,
    Vision.IFridgeVisionService vision,
    IProductNameResolver resolver,
    IFridgeScanStore scans,
    IUserFridgeStore fridge,
    CatalogueIndex index,
    ICurrentUser caller,
    PlanAccessResolver plans,
    SnapFridgeOptions options,
    ScanMonthlyCap monthlyCap,
    TimeProvider timeProvider,
    ILogger<ScanFridgePhotoHandler> logger)
{
    /// <summary>
    /// The access check alone (<see cref="SnapFridgeAccess"/>): guests 401, feature off 403 <c>feature-disabled</c>, below
    /// Pro 403 <c>feature-requires-pro</c>. The endpoint calls it before it reads the upload, so a caller who may not scan
    /// never gets a body or media-type error (413 / 415 / 400). <see cref="HandleAsync"/> runs it again.
    /// </summary>
    public Task EnsureAccessAsync(CancellationToken cancellationToken) => SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);

    public async Task<FridgeScanDto> HandleAsync(ScanFridgePhotoCommand command, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        var dailyLimit = SnapFridgeRules.DailyLimitFor(level, options);
        _ = index.Current; // 503 catalogue-not-ready before anything is reserved

        // 1. The photo, in memory only.
        if (command.Length > ImageLimits.MaxUploadBytes)
        {
            Reject(ImageRejection.TooLarge);
        }

        var photo = await processor.ProcessScanPhotoAsync(command.Content, options.MaxImageEdge, cancellationToken);
        if (photo.Rejection is { } rejection || photo.Jpeg is null)
        {
            Reject(photo.Rejection ?? ImageRejection.Invalid);
        }

        var jpeg = photo.Jpeg!;
        var sha256 = SHA256.HashData(jpeg);

        // 2. The monthly cap of all users.
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await monthlyCap.EnsureAvailableAsync(scans, now, cancellationToken);

        // 3. Reserve: repeat, quota, or a new Processing row.
        var windowStart = SnapFridgeRules.WindowStart(now);
        var staleBefore = now - SnapFridgeRules.StaleProcessingAfter;
        var reservation = await scans.ReserveAsync(
            new ScanReservationRequest(
                userId,
                sha256,
                photo.Width,
                photo.Height,
                command.IdempotencyKey,
                dailyLimit,
                now,
                windowStart,
                now - SnapFridgeRules.DuplicateWindow,
                staleBefore),
            cancellationToken);

        switch (reservation.Kind)
        {
            case ScanReservationKind.QuotaExceeded:
            {
                SnapFridgeTelemetry.CountScan("quota-exceeded");
                var resetsAt = SnapFridgeRules.ResetsAt(reservation.OldestCountedInWindow, now);
                LogQuotaExceeded(logger, reservation.UsedInWindow, dailyLimit ?? 0);
                throw new ScanQuotaExceededException(dailyLimit ?? 0, reservation.UsedInWindow, Utc.From(resetsAt), resetsAt - now);
            }

            case ScanReservationKind.Existing when reservation.Existing is { } existing:
                SnapFridgeTelemetry.CountScan("repeated");
                LogRepeated(logger, existing.Id, existing.Status);
                return await ToDtoAsync(existing, userId, dailyLimit, now, staleBefore, language, repeated: true, cancellationToken);

            case ScanReservationKind.Reserved when reservation.ScanId != Guid.Empty:
                break;

            default:
                throw new InvalidOperationException($"The scan store returned an invalid reservation ({reservation.Kind}).");
        }

        // 4. Vision, then 5. resolve and store. Any failure gives the quota slot back.
        var scanId = reservation.ScanId;
        var started = timeProvider.GetTimestamp();
        Vision.FridgeVisionResult result;
        IReadOnlyList<NewScanDetection> detections;
        try
        {
            result = await vision.DetectAsync(new Vision.FridgeVisionImage(jpeg, ScanPhotoResult.ContentType), cancellationToken);
            detections = ScanDetections.Build(result.Items, resolver, Guid.CreateVersion7);
        }
        catch (Exception ex)
        {
            var code = ex switch
            {
                Vision.FridgeVisionUnavailableException => ScanFailureCodes.VisionUnavailable,
                OperationCanceledException => ScanFailureCodes.Cancelled,
                _ => ScanFailureCodes.Error,
            };
            var failedAfter = ElapsedMs(started);
            await scans.FailAsync(scanId, code, failedAfter, CancellationToken.None);
            SnapFridgeTelemetry.CountScan("failed");
            LogFailed(logger, scanId, code, failedAfter);
            throw;
        }

        var quality = ScanDetections.ToDomain(result.ImageQuality);
        var latencyMs = (int)Math.Min(int.MaxValue, Math.Round(result.Elapsed.TotalMilliseconds));
        var completion = new ScanCompletion(
            quality,
            Truncate(result.Model, 100),
            result.FromFallback,
            (int)Math.Min(int.MaxValue, result.Usage.InputTokens),
            (int)Math.Min(int.MaxValue, result.Usage.OutputTokens),
            result.Usage.CostUsd,
            latencyMs,
            IsPoorPhoto: detections.Count == 0 && quality != ScanImageQuality.None,
            detections);

        // The answer is paid for: store it even if the client has gone.
        var countsTowardQuota = await scans.CompleteAsync(
            scanId, completion, Math.Max(0, options.PoorPhotoAllowance), windowStart, CancellationToken.None);

        SnapFridgeTelemetry.CountScan("completed");
        SnapFridgeTelemetry.Latency.Record(latencyMs);
        if (result.FromFallback)
        {
            SnapFridgeTelemetry.Fallbacks.Add(1);
        }

        if (result.Usage.CostUsd is { } cost)
        {
            SnapFridgeTelemetry.Cost.Add((double)cost);
        }

        foreach (var detection in detections)
        {
            SnapFridgeTelemetry.Detections.Add(1, new KeyValuePair<string, object?>("review", detection.Review.ToString()));
        }

        LogCompleted(
            logger,
            scanId,
            completion.Model,
            completion.FromFallback,
            completion.PromptTokens,
            completion.CompletionTokens,
            completion.CostUsd,
            latencyMs,
            detections.Count,
            detections.Count(d => d.Review == DetectionReview.Ready),
            detections.Count(d => d.Review == DetectionReview.Unmatched),
            quality,
            countsTowardQuota);

        var record = new FridgeScanRecord(
            scanId,
            userId,
            now,
            FridgeScanStatus.Completed,
            quality,
            countsTowardQuota,
            null,
            [
                .. detections.Select(d => new ScanDetectionRecord(
                    d.Id, d.Position, d.Label, d.Category, d.Confidence, d.Evidence, d.VisibleCount, d.MatchKind,
                    d.ProductId, d.AlternativeProductIds, d.Review, null, null)),
            ]);
        return await ToDtoAsync(record, userId, dailyLimit, now, staleBefore, language, repeated: false, CancellationToken.None);
    }

    private async Task<FridgeScanDto> ToDtoAsync(
        FridgeScanRecord scan,
        Guid userId,
        int? dailyLimit,
        DateTime now,
        DateTime staleBefore,
        Language language,
        bool repeated,
        CancellationToken cancellationToken)
    {
        var usage = await scans.GetUsageAsync(userId, SnapFridgeRules.WindowStart(now), staleBefore, cancellationToken);
        var items = await fridge.ListAsync(userId, cancellationToken);
        return ScanDetections.ToDto(
            scan,
            index.Current,
            language,
            items.ToDictionary(i => i.ProductId),
            ScanDetections.Quota(dailyLimit, usage, now),
            repeated);
    }

    [DoesNotReturn]
    private void Reject(ImageRejection rejection)
    {
        SnapFridgeTelemetry.CountScan("image-rejected");
        LogImageRejected(logger, rejection);
        throw new ImageRejectedException(rejection) { InvalidIsBadRequest = true };
    }

    private int ElapsedMs(long started) =>
        (int)Math.Min(int.MaxValue, Math.Round(timeProvider.GetElapsedTime(started).TotalMilliseconds));

    private static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? "unknown" : value.Length <= max ? value : value[..max];

    [LoggerMessage(Level = LogLevel.Information,
        Message = "SnapMyFridge scan {ScanId} completed: model {Model}, fallback {FromFallback}, tokens {PromptTokens}/{CompletionTokens}, " +
                  "cost {CostUsd} USD, {LatencyMs} ms, {ItemCount} items ({ReadyCount} ready, {UnmatchedCount} unmatched), quality {ImageQuality}, counts {CountsTowardQuota}")]
    private static partial void LogCompleted(
        ILogger logger,
        Guid scanId,
        string model,
        bool fromFallback,
        int promptTokens,
        int completionTokens,
        decimal? costUsd,
        int latencyMs,
        int itemCount,
        int readyCount,
        int unmatchedCount,
        ScanImageQuality imageQuality,
        bool countsTowardQuota);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SnapMyFridge scan {ScanId} failed ({FailureCode}) after {LatencyMs} ms; no quota used")]
    private static partial void LogFailed(ILogger logger, Guid scanId, string failureCode, int latencyMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "SnapMyFridge repeat: earlier scan {ScanId} ({Status}) returned, no AI call")]
    private static partial void LogRepeated(ILogger logger, Guid scanId, FridgeScanStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "SnapMyFridge daily limit reached ({Used} of {Limit})")]
    private static partial void LogQuotaExceeded(ILogger logger, int used, int limit);

    [LoggerMessage(Level = LogLevel.Information, Message = "SnapMyFridge photo refused ({Rejection}); no quota used")]
    private static partial void LogImageRejected(ILogger logger, ImageRejection rejection);
}

/// <summary>Use case: the caller's quota over the rolling 24-hour window (<c>GET /me/fridge/scans/quota</c>). Pro and above.</summary>
public sealed class GetScanQuotaHandler(IFridgeScanStore scans, ICurrentUser caller, PlanAccessResolver plans, SnapFridgeOptions options, TimeProvider timeProvider)
{
    public async Task<ScanQuotaDto> HandleAsync(CancellationToken cancellationToken)
    {
        var (userId, level) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var usage = await scans.GetUsageAsync(userId, SnapFridgeRules.WindowStart(now), now - SnapFridgeRules.StaleProcessingAfter, cancellationToken);
        return ScanDetections.Quota(SnapFridgeRules.DailyLimitFor(level, options), usage, now);
    }
}

/// <summary>Use case: a page of the caller's scan history, newest first (<c>GET /me/fridge/scans</c>). Pro and above.</summary>
public sealed class ListScansHandler(IFridgeScanStore scans, ICurrentUser caller, PlanAccessResolver plans, SnapFridgeOptions options)
{
    public async Task<FridgeScanListResponse> HandleAsync(ListScansQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (userId, _) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        var page = await scans.ListAsync(userId, (query.Page - 1) * query.PageSize, query.PageSize, cancellationToken);
        return new FridgeScanListResponse(
            [
                .. page.Items.Select(s => new FridgeScanSummaryDto(
                    s.Id, Utc.From(s.CreatedAt), s.Status, s.ImageQuality, s.DetectionCount, s.AcceptedCount, Utc.From(s.ConfirmedAt))),
            ],
            query.Page,
            query.PageSize,
            page.Total);
    }
}

/// <summary>
/// Use case: one of the caller's scans (<c>GET /me/fridge/scans/{id}</c>), with the fridge flags as they are now. Pro and
/// above. Another user's scan is 404, like one that does not exist.
/// </summary>
public sealed class GetScanHandler(
    IFridgeScanStore scans,
    IUserFridgeStore fridge,
    CatalogueIndex index,
    ICurrentUser caller,
    PlanAccessResolver plans,
    SnapFridgeOptions options,
    TimeProvider timeProvider)
{
    public async Task<FridgeScanDto> HandleAsync(ScanIdQuery query, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (userId, level) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        var catalogue = index.Current;
        var scan = await scans.GetAsync(userId, query.ScanId, cancellationToken)
            ?? throw new EntityNotFoundException("FridgeScan", query.ScanId.ToString());

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var usage = await scans.GetUsageAsync(userId, SnapFridgeRules.WindowStart(now), now - SnapFridgeRules.StaleProcessingAfter, cancellationToken);
        var items = await fridge.ListAsync(userId, cancellationToken);
        return ScanDetections.ToDto(
            scan,
            catalogue,
            language,
            items.ToDictionary(i => i.ProductId),
            ScanDetections.Quota(SnapFridgeRules.DailyLimitFor(level, options), usage, now),
            repeated: false);
    }
}

/// <summary>
/// Use case: confirm a scan (<c>POST /me/fridge/scans/{id}/confirm</c>). Pro and above.
/// <list type="number">
/// <item>Every product must be an active catalogue product (400 on <c>items[i].productId</c>); every detection id must belong
/// to the scan (400 on <c>items[i].detectionId</c>). Unmatched detections can only be saved with a product the user chose.</item>
/// <item>404 for a scan the caller does not own; 409 <c>scan-already-confirmed</c>; 409 <c>scan-not-confirmable</c> while it
/// is processing or after it failed.</item>
/// <item>Only the listed items are added (source <c>scan</c>); a product already in the fridge keeps its row, and its quantity
/// or expiry changes only when the user sent a new one. Nothing is ever removed or lowered. Over the fridge cap: 409
/// <c>fridge-full</c>, nothing written.</item>
/// <item>Each detection is recorded as accepted (proposed product kept), edited (another product) or rejected (not listed).</item>
/// </list>
/// </summary>
public sealed partial class ConfirmScanHandler(
    IFridgeScanStore scans,
    CatalogueIndex index,
    ICurrentUser caller,
    PlanAccessResolver plans,
    SnapFridgeOptions options,
    FridgeOptions fridgeOptions,
    ILogger<ConfirmScanHandler> logger)
{
    public async Task<ConfirmScanResponse> HandleAsync(ConfirmScanCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        var data = index.Current;
        var items = command.Body.Items;

        var failures = new List<ValidationFailure>();
        for (var i = 0; i < items.Count; i++)
        {
            var productId = items[i].ProductId;
            if (!data.Products.TryGetValue(productId, out var product) || product.Status != ProductStatus.Active)
            {
                failures.Add(new ValidationFailure($"items[{i}].productId", "This is not an active catalogue product.", productId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var scan = await scans.GetAsync(userId, command.ScanId, cancellationToken)
            ?? throw new EntityNotFoundException("FridgeScan", command.ScanId.ToString());
        ThrowIfNotConfirmable(scan.Status);

        var detections = scan.Detections.ToDictionary(d => d.Id);
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].DetectionId is { } detectionId && !detections.ContainsKey(detectionId))
            {
                failures.Add(new ValidationFailure($"items[{i}].detectionId", "This detection is not part of the scan.", detectionId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var chosen = items.Where(i => i.DetectionId is not null).ToDictionary(i => i.DetectionId!.Value, i => i.ProductId);
        List<DetectionDecision> decisions =
        [
            .. scan.Detections.Select(d => chosen.TryGetValue(d.Id, out var productId)
                ? new DetectionDecision(d.Id, productId == d.ProductId ? DetectionOutcome.Accepted : DetectionOutcome.Edited, productId)
                : new DetectionDecision(d.Id, DetectionOutcome.Rejected, null)),
        ];
        List<FridgeAddition> additions =
        [
            .. items.Select(i => new FridgeAddition(i.ProductId, i.Quantity?.ToQuantity(), i.ExpiresOn, FridgeItemSource.Scan)),
        ];

        var outcome = await scans.ConfirmAsync(userId, command.ScanId, new ScanConfirmation(additions, decisions), fridgeOptions.Limit, cancellationToken);
        switch (outcome.Status)
        {
            case ConfirmScanStatus.NotFound:
                throw new EntityNotFoundException("FridgeScan", command.ScanId.ToString());
            case ConfirmScanStatus.AlreadyConfirmed:
                ThrowIfNotConfirmable(FridgeScanStatus.Confirmed);
                break;
            case ConfirmScanStatus.NotConfirmable:
                ThrowIfNotConfirmable(FridgeScanStatus.Failed);
                break;
            case ConfirmScanStatus.FridgeFull:
                throw new StateConflictException(FridgeProblemCodes.FridgeFull, "The fridge is full.");
        }

        foreach (var decision in decisions)
        {
            SnapFridgeTelemetry.Decisions.Add(1, new KeyValuePair<string, object?>("outcome", decision.Outcome.ToString()));
        }

        var userAdded = items.Count(i => i.DetectionId is null);
        if (userAdded > 0)
        {
            SnapFridgeTelemetry.Decisions.Add(userAdded, new KeyValuePair<string, object?>("outcome", "UserAdded"));
        }

        LogConfirmed(
            logger,
            command.ScanId,
            decisions.Count(d => d.Outcome == DetectionOutcome.Accepted),
            decisions.Count(d => d.Outcome == DetectionOutcome.Edited),
            decisions.Count(d => d.Outcome == DetectionOutcome.Rejected),
            userAdded,
            outcome.Added,
            outcome.Updated);

        return new ConfirmScanResponse(outcome.Added, outcome.Updated, outcome.Unchanged, outcome.FridgeCount);
    }

    private static void ThrowIfNotConfirmable(FridgeScanStatus status)
    {
        switch (status)
        {
            case FridgeScanStatus.Completed:
                return;
            case FridgeScanStatus.Confirmed:
                throw new StateConflictException(ScanProblemCodes.ScanAlreadyConfirmed, "The scan is already confirmed.");
            default:
                throw new StateConflictException(ScanProblemCodes.ScanNotConfirmable, "The scan has no result to confirm.");
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "SnapMyFridge scan {ScanId} confirmed: {Accepted} accepted, {Edited} edited, {Rejected} rejected, {UserAdded} added by the user; fridge +{Added} new, {Updated} updated")]
    private static partial void LogConfirmed(ILogger logger, Guid scanId, int accepted, int edited, int rejected, int userAdded, int added, int updated);
}

/// <summary>
/// Use case: delete one of the caller's scans from the history (<c>DELETE /me/fridge/scans/{id}</c>). Pro and above. Never
/// touches the fridge. 404 when the caller has no such scan.
/// </summary>
public sealed class DeleteScanHandler(IFridgeScanStore scans, ICurrentUser caller, PlanAccessResolver plans, SnapFridgeOptions options)
{
    public async Task HandleAsync(ScanIdQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (userId, _) = await SnapFridgeAccess.RequireAsync(caller, plans, options, cancellationToken);
        if (!await scans.DeleteAsync(userId, query.ScanId, cancellationToken))
        {
            throw new EntityNotFoundException("FridgeScan", query.ScanId.ToString());
        }
    }
}

/// <summary>
/// Use case: SnapMyFridge statistics for admins (<c>GET /admin/fridge-scans/stats</c>): daily counts, cost, failure,
/// fallback and acceptance rates, and the top unmatched labels. Admin and above with 2FA (<see cref="AdminAccess.RequireAdmin"/>).
/// Read-only, so no audit row.
/// </summary>
public sealed class FridgeScanStatsHandler(IFridgeScanStore scans, ICurrentUser caller, SnapFridgeOptions options, TimeProvider timeProvider)
{
    public async Task<FridgeScanStatsResponse> HandleAsync(FridgeScanStatsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var since = SnapFridgeRules.DayStart(now).AddDays(-(query.Days - 1));
        var stats = await scans.GetStatsAsync(since, query.Top, cancellationToken);
        var monthToDate = await scans.CountSinceAsync(SnapFridgeRules.MonthStart(now), cancellationToken);

        static double Rate(int part, int whole) => whole <= 0 ? 0 : Math.Round((double)part / whole, 4);

        return new FridgeScanStatsResponse(
            query.Days,
            monthToDate,
            Math.Max(0, options.MonthlyCap),
            [
                .. stats.Days.Select(d => new FridgeScanDayStatsDto(
                    d.Day,
                    d.Scans,
                    d.Failed,
                    d.FromFallback,
                    d.PoorPhotos,
                    d.Confirmed,
                    d.CostUsd,
                    d.AverageLatencyMs,
                    Rate(d.Failed, d.Scans),
                    Rate(d.FromFallback, d.Scans),
                    Rate(d.Accepted, d.Detections),
                    Rate(d.Edited, d.Detections),
                    Rate(d.Rejected, d.Detections),
                    Rate(d.ReadyAccepted, d.ReadyShown))),
            ],
            [.. stats.TopUnmatched.Select(u => new UnmatchedLabelDto(u.Label, u.Count))]);
    }
}

/// <summary>
/// Use case: the daily retention purge (a step of <c>POST /ops/jobs/scan-retention</c>, no signed-in caller): deletes scan history older than
/// <see cref="SnapFridgeOptions.HistoryRetentionDays"/> (default 90). Never touches fridge items. The same job also
/// deletes spin-ledger rows older than <see cref="Spins.SpinRules.Retention"/> (3 days; the spin limits only look at the
/// last 24 hours). Returns the number of scans deleted.
/// </summary>
public sealed class PurgeScanHistoryHandler(
    IFridgeScanStore scans,
    Abstractions.Spins.ISpinUsageStore spins,
    SnapFridgeOptions options,
    TimeProvider timeProvider)
{
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var days = Math.Max(1, options.HistoryRetentionDays);
        var deleted = await scans.PurgeOlderThanAsync(now.AddDays(-days), cancellationToken);
        await spins.PurgeOlderThanAsync(now - Spins.SpinRules.Retention, cancellationToken);
        return deleted;
    }
}
