using FluentValidation;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.MyFridge.Scans;

/// <summary>Problem codes of the SnapMyFridge use cases (sent as the Problem Details <c>code</c> extension).</summary>
public static class ScanProblemCodes
{
    /// <summary>429: the scans of the rolling 24-hour window are used up (Pro: 3 per 24 hours). With <c>Retry-After</c>.</summary>
    public const string ScanQuotaExceeded = "scan-quota-exceeded";

    /// <summary>503: the photo could not be analysed (AI failure after the fallback) or the monthly cap is reached. No quota used. With <c>Retry-After</c>.</summary>
    public const string ScanUnavailable = "scan-unavailable";

    /// <summary>409: the scan was already confirmed.</summary>
    public const string ScanAlreadyConfirmed = "scan-already-confirmed";

    /// <summary>409: the scan has no result to confirm (still processing, or failed).</summary>
    public const string ScanNotConfirmable = "scan-not-confirmable";
}

// ---------------------------------------------------------------- Exceptions

/// <summary>
/// The caller's scan limit of the rolling 24-hour window is used up. Maps to <b>429</b> <c>scan-quota-exceeded</c> with
/// <c>Retry-After</c> (seconds until the oldest counted scan is 24 hours old) and the <c>limit</c>, <c>used</c> and <c>resetsAt</c> extensions.
/// </summary>
public sealed class ScanQuotaExceededException : Exception
{
    public ScanQuotaExceededException(int limit, int used, DateTimeOffset resetsAt, TimeSpan retryAfter)
        : base($"The scan limit ({limit}) of the last 24 hours is used up.")
    {
        Limit = limit;
        Used = used;
        ResetsAt = resetsAt;
        RetryAfter = retryAfter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : retryAfter;
    }

    public ScanQuotaExceededException()
        : base("The daily scan limit is used up.")
    {
    }

    public ScanQuotaExceededException(string message)
        : base(message)
    {
    }

    public ScanQuotaExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int Limit { get; }

    public int Used { get; }

    public DateTimeOffset ResetsAt { get; }

    public TimeSpan RetryAfter { get; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Scanning is unavailable for a while (the monthly cap of all users is reached). Maps to <b>503</b> <c>scan-unavailable</c>
/// with <c>Retry-After</c>. The vision failure itself is <see cref="Vision.FridgeVisionUnavailableException"/>, mapped the same way.
/// </summary>
public sealed class ScanUnavailableException : Exception
{
    public ScanUnavailableException(TimeSpan retryAfter)
        : base("Scanning is unavailable for now.")
    {
        RetryAfter = retryAfter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : retryAfter;
    }

    public ScanUnavailableException()
        : this(TimeSpan.FromMinutes(1))
    {
    }

    public ScanUnavailableException(string message)
        : base(message)
    {
    }

    public ScanUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TimeSpan RetryAfter { get; } = TimeSpan.FromMinutes(1);
}

// ---------------------------------------------------------------- Contracts

/// <summary>One fridge photo scan: what the AI saw, how it matched the catalogue, and the caller's quota.</summary>
/// <param name="Id">The scan id (confirm, read or delete it with this).</param>
/// <param name="Status"><c>processing</c> (another request is still analysing the same photo), <c>completed</c> (ready for review), <c>confirmed</c>, <c>discarded</c> or <c>failed</c>.</param>
/// <param name="CreatedAt">When the photo was sent (UTC).</param>
/// <param name="ImageQuality">A photo problem the AI reported: <c>none</c>, <c>blurry</c>, <c>tooDark</c>, <c>noFoodVisible</c> or <c>partlyVisible</c>. With no detections and a problem, show the photo tips.</param>
/// <param name="Detections">The proposals, in the AI's order (duplicates of one product already merged). Nothing is in the fridge until the scan is confirmed.</param>
/// <param name="Quota">The caller's quota (rolling 24 hours) after this scan.</param>
/// <param name="ConfirmedAt">When it was confirmed (UTC), or null.</param>
/// <param name="Repeated">True when this is an earlier scan returned again (same <c>Idempotency-Key</c>, or the same photo within 24 hours): no AI call and no quota used.</param>
public sealed record FridgeScanDto(
    Guid Id,
    FridgeScanStatus Status,
    DateTimeOffset CreatedAt,
    ScanImageQuality ImageQuality,
    IReadOnlyList<ScanDetectionDto> Detections,
    ScanQuotaDto Quota,
    DateTimeOffset? ConfirmedAt,
    bool Repeated);

/// <summary>
/// One product the AI proposes. Plain text only. The AI never supplies product ids, brands, weights, volumes or dates:
/// <c>match</c> and <c>alternatives</c> come from the catalogue, and quantity and expiry stay empty until the user sets them.
/// </summary>
/// <param name="Id">The detection id (send it back in the confirm request).</param>
/// <param name="Label">The AI's generic English name ("cherry tomato"); plain text, 2–60 characters.</param>
/// <param name="Category">The AI's product group.</param>
/// <param name="Confidence"><c>high</c>, <c>medium</c> or <c>low</c>.</param>
/// <param name="Evidence"><c>itemVisible</c>, <c>labelReadable</c>, <c>partlyHidden</c> or <c>packagingOnly</c>.</param>
/// <param name="Review"><c>ready</c> (tick by default, unless <c>alreadyInFridge</c>), <c>needsReview</c> ("Check this": unticked, offer <c>alternatives</c>) or <c>unmatched</c> (cannot be ticked until the user picks a product).</param>
/// <param name="Match">The proposed catalogue product and how the label matched it; null when unmatched.</param>
/// <param name="Alternatives">Up to 3 other catalogue products to offer.</param>
/// <param name="VisibleCount">A one-tap quantity suggestion ("3 pieces?") for a countable product seen with high confidence (1–12); null otherwise. Never applied automatically.</param>
/// <param name="AlreadyInFridge">True when the proposed (or, after confirm, the chosen) product is already in the caller's fridge: unticked by default, labelled "Already in your fridge".</param>
/// <param name="CurrentQuantity">The quantity stored in the fridge for that product, or null.</param>
/// <param name="Outcome">After confirm: <c>accepted</c>, <c>edited</c> (another product chosen) or <c>rejected</c>; null before.</param>
/// <param name="FinalProduct">After confirm: the product that was added for it; null otherwise.</param>
public sealed record ScanDetectionDto(
    Guid Id,
    string Label,
    DetectionCategory Category,
    DetectionConfidence Confidence,
    DetectionEvidence Evidence,
    DetectionReview Review,
    ScanProductMatchDto? Match,
    IReadOnlyList<ProductDto> Alternatives,
    int? VisibleCount,
    bool AlreadyInFridge,
    QuantityDto? CurrentQuantity,
    DetectionOutcome? Outcome,
    ProductDto? FinalProduct);

/// <summary>A catalogue product proposed for a detection.</summary>
/// <param name="Product">The product, named in the request language (<c>matchedSynonym</c> is always null here).</param>
/// <param name="Kind"><c>exact</c>, <c>synonym</c>, <c>generalised</c> ("cherry tomato" → tomato) or <c>fuzzy</c>.</param>
public sealed record ScanProductMatchDto(ProductDto Product, DetectionMatchKind Kind);

/// <summary>
/// The caller's SnapMyFridge quota over a <b>rolling 24-hour window</b> (not a calendar day): a scan counts for 24 hours
/// after it was made. The field names stay from the earlier per-day quota.
/// </summary>
/// <param name="DailyLimit">Scans allowed per rolling 24 hours (3 for Pro); null when there is no limit (Premium and above).</param>
/// <param name="UsedToday">Scans that counted in the last 24 hours (failed scans, repeats and up to 3 poor photos do not count).</param>
/// <param name="Remaining">Scans left now; null when there is no limit.</param>
/// <param name="ResetsAt">When one more scan is free: the oldest counted scan of the last 24 hours + 24 h (now + 24 h when none is counted).</param>
public sealed record ScanQuotaDto(int? DailyLimit, int UsedToday, int? Remaining, DateTimeOffset ResetsAt);

/// <summary>A page of the caller's scan history (newest first). Only completed, confirmed and discarded scans are listed.</summary>
/// <param name="Items">The scans on this page.</param>
/// <param name="Page">The page number (from 1).</param>
/// <param name="PageSize">The page size.</param>
/// <param name="Total">Listed scans overall.</param>
public sealed record FridgeScanListResponse(IReadOnlyList<FridgeScanSummaryDto> Items, int Page, int PageSize, int Total);

/// <summary>One scan in the history list.</summary>
/// <param name="Id">The scan id.</param>
/// <param name="CreatedAt">When it was made (UTC).</param>
/// <param name="Status"><c>completed</c>, <c>confirmed</c> or <c>discarded</c>.</param>
/// <param name="ImageQuality">The photo problem the AI reported.</param>
/// <param name="DetectionCount">Products the AI proposed.</param>
/// <param name="AddedCount">Proposals the user kept when confirming (accepted or edited).</param>
/// <param name="ConfirmedAt">When it was confirmed (UTC), or null.</param>
public sealed record FridgeScanSummaryDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    FridgeScanStatus Status,
    ScanImageQuality ImageQuality,
    int DetectionCount,
    int AddedCount,
    DateTimeOffset? ConfirmedAt);

/// <summary>One product to put in the fridge from a scan.</summary>
/// <param name="DetectionId">The detection it comes from; null for a product the AI missed and the user added.</param>
/// <param name="ProductId">An active catalogue product (the proposed one, an alternative, or one the user searched for).</param>
/// <param name="Quantity">Optional quantity, set by the user. On a product already in the fridge it replaces the stored one; left out, the stored one stays.</param>
/// <param name="ExpiresOn">Optional best-before date (2000-01-01 to 10 years ahead), set by the user. Same merge rule as <c>quantity</c>.</param>
public sealed record ConfirmScanItem(Guid? DetectionId, Guid ProductId, QuantityDto? Quantity = null, DateOnly? ExpiresOn = null);

/// <summary>
/// The body of <c>POST /api/v1/me/fridge/scans/{id}/confirm</c>: the ticked items only. Detections not listed are recorded as
/// rejected. May be empty (everything rejected).
/// </summary>
/// <param name="Items">0–100 items; no product twice, no detection twice.</param>
public sealed record ConfirmScanRequest(IReadOnlyList<ConfirmScanItem> Items);

/// <summary>What a confirm did to the fridge (it never removes or lowers anything).</summary>
/// <param name="Added">Products that were not in the fridge and now are.</param>
/// <param name="Updated">Products already there whose quantity or expiry the user changed.</param>
/// <param name="Unchanged">Products already there that stayed as they were.</param>
/// <param name="FridgeCount">Items in the fridge now.</param>
public sealed record ConfirmScanResponse(int Added, int Updated, int Unchanged, int FridgeCount);

/// <summary>Admin statistics of SnapMyFridge (<c>GET /api/v1/admin/fridge-scans/stats</c>).</summary>
/// <param name="Days">Days covered (the window ends today, UTC).</param>
/// <param name="MonthToDate">Scans of all users since the start of the UTC month.</param>
/// <param name="MonthlyCap">The configured monthly cap.</param>
/// <param name="Daily">Per UTC day with scans, oldest first.</param>
/// <param name="TopUnmatchedLabels">The most frequent labels that matched no catalogue product (catalogue gaps).</param>
public sealed record FridgeScanStatsResponse(
    int Days,
    int MonthToDate,
    int MonthlyCap,
    IReadOnlyList<FridgeScanDayStatsDto> Daily,
    IReadOnlyList<UnmatchedLabelDto> TopUnmatchedLabels);

/// <summary>One UTC day of scans.</summary>
/// <param name="Day">The UTC date.</param>
/// <param name="Scans">All scans.</param>
/// <param name="Failed">Failed scans (no quota used).</param>
/// <param name="FromFallback">Scans answered by the fallback model.</param>
/// <param name="PoorPhotos">Scans with no items and a photo problem.</param>
/// <param name="Confirmed">Confirmed scans.</param>
/// <param name="CostUsd">Provider cost in USD.</param>
/// <param name="AverageLatencyMs">Average vision latency of successful scans.</param>
/// <param name="FailureRate">Failed ÷ scans (0–1).</param>
/// <param name="FallbackRate">From fallback ÷ scans (0–1).</param>
/// <param name="AcceptanceRate">Accepted ÷ detections shown in confirmed scans (0–1; 0 when none).</param>
/// <param name="EditRate">Edited ÷ detections shown in confirmed scans.</param>
/// <param name="RejectionRate">Rejected ÷ detections shown in confirmed scans.</param>
/// <param name="ReadyAcceptanceRate">Accepted ÷ Ready detections shown in confirmed scans (the Ready tier's precision proxy).</param>
public sealed record FridgeScanDayStatsDto(
    DateOnly Day,
    int Scans,
    int Failed,
    int FromFallback,
    int PoorPhotos,
    int Confirmed,
    decimal CostUsd,
    int AverageLatencyMs,
    double FailureRate,
    double FallbackRate,
    double AcceptanceRate,
    double EditRate,
    double RejectionRate,
    double ReadyAcceptanceRate);

/// <summary>An unmatched label and how often the AI reported it.</summary>
/// <param name="Label">The lower-cased label (plain text).</param>
/// <param name="Count">Occurrences.</param>
public sealed record UnmatchedLabelDto(string Label, int Count);

// ---------------------------------------------------------------- Commands and queries

/// <summary>A fridge photo upload (<c>POST /api/v1/me/fridge/scans</c>, multipart field <c>file</c>).</summary>
/// <param name="Content">The file's bytes (read once).</param>
/// <param name="Length">The declared length in bytes.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header, or null.</param>
public sealed record ScanFridgePhotoCommand(Stream Content, long Length, string? IdempotencyKey);

/// <summary>A page of history (<c>GET /api/v1/me/fridge/scans?page=&amp;pageSize=</c>).</summary>
/// <param name="Page">From 1 (default 1).</param>
/// <param name="PageSize">1–50 (default 20).</param>
public sealed record ListScansQuery(int Page = 1, int PageSize = SnapFridgeRules.DefaultPageSize);

/// <summary>A scan named in the URL (get, delete).</summary>
/// <param name="ScanId">The scan id from the route.</param>
public sealed record ScanIdQuery(Guid ScanId);

/// <summary>Confirm a scan: the route's id and the body.</summary>
/// <param name="ScanId">The scan id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record ConfirmScanCommand(Guid ScanId, ConfirmScanRequest Body);

/// <summary>The admin statistics window (<c>GET /api/v1/admin/fridge-scans/stats?days=</c>).</summary>
/// <param name="Days">1–90 days ending today (default 30).</param>
/// <param name="Top">How many unmatched labels (1–100, default 25).</param>
public sealed record FridgeScanStatsQuery(int Days = 30, int Top = 25);

// ---------------------------------------------------------------- Validators

/// <summary>
/// Rules for <see cref="ScanFridgePhotoCommand"/>: a non-empty file (size answers 413, type 415, unreadable 400 in the
/// handler); an <c>Idempotency-Key</c> of 1–64 printable ASCII characters when present.
/// </summary>
public sealed class ScanFridgePhotoCommandValidator : AbstractValidator<ScanFridgePhotoCommand>
{
    public ScanFridgePhotoCommandValidator()
    {
        RuleFor(c => c.Content).NotNull().OverridePropertyName("file");
        RuleFor(c => c.Length).GreaterThan(0).WithMessage("'file' is empty.").OverridePropertyName("file");
        RuleFor(c => c.IdempotencyKey)
            .Must(IsValidKey)
            .When(c => c.IdempotencyKey is not null)
            .WithMessage($"'Idempotency-Key' must be 1–{SnapFridgeRules.MaxClientKeyLength} printable ASCII characters.")
            .OverridePropertyName("Idempotency-Key");
    }

    /// <summary>1–64 characters, each printable ASCII (0x21–0x7E).</summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: > 0 and <= SnapFridgeRules.MaxClientKeyLength } && key.All(c => c is >= '!' and <= '~');
}

/// <summary>Rules for <see cref="ListScansQuery"/>.</summary>
public sealed class ListScansQueryValidator : AbstractValidator<ListScansQuery>
{
    public ListScansQueryValidator()
    {
        RuleFor(q => q.Page).GreaterThanOrEqualTo(1).LessThanOrEqualTo(10_000);
        RuleFor(q => q.PageSize).InclusiveBetween(1, SnapFridgeRules.MaxPageSize);
    }
}

/// <summary>Rules for <see cref="ScanIdQuery"/>.</summary>
public sealed class ScanIdQueryValidator : AbstractValidator<ScanIdQuery>
{
    public ScanIdQueryValidator()
    {
        RuleFor(q => q.ScanId).NotEmpty();
    }
}

/// <summary>
/// Rules for <see cref="ConfirmScanCommand"/>: a scan id; 0–100 items, none null; product ids not empty and not repeated;
/// detection ids not empty and not repeated when given; quantities and expiry dates valid. Whether the products are active
/// and the detections belong to the scan is checked by the handler (400 on the item).
/// </summary>
public sealed class ConfirmScanCommandValidator : AbstractValidator<ConfirmScanCommand>
{
    public ConfirmScanCommandValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RuleFor(c => c.ScanId).NotEmpty().OverridePropertyName("id");
        RuleFor(c => c.Body).NotNull().OverridePropertyName("body");
        When(c => c.Body is not null, () =>
        {
            RuleFor(c => c.Body.Items).NotNull().OverridePropertyName("items");
            When(c => c.Body.Items is not null, () =>
            {
                RuleFor(c => c.Body.Items.Count)
                    .LessThanOrEqualTo(FridgeRules.MaxItemsPerRequest)
                    .OverridePropertyName("items");
                RuleForEach(c => c.Body.Items).NotNull().OverridePropertyName("items").ChildRules(item =>
                {
                    item.RuleFor(i => i.ProductId).NotEmpty();
                    item.RuleFor(i => i.DetectionId).Must(id => id is null || id != Guid.Empty)
                        .WithMessage("'{PropertyName}' must not be empty.");
                    item.RuleFor(i => i.Quantity!).SetValidator(new QuantityDtoValidator()).When(i => i.Quantity is not null);
                    item.RuleFor(i => i.ExpiresOn).ValidExpiresOn(timeProvider);
                });
                RuleFor(c => c.Body.Items)
                    .Must(items => items.Where(i => i is not null).Select(i => i.ProductId).Distinct().Count() == items.Count(i => i is not null))
                    .WithMessage("'items' must not contain the same product twice.")
                    .OverridePropertyName("items");
                RuleFor(c => c.Body.Items)
                    .Must(items =>
                    {
                        var ids = items.Where(i => i?.DetectionId is not null).Select(i => i.DetectionId!.Value).ToList();
                        return ids.Distinct().Count() == ids.Count;
                    })
                    .WithMessage("'items' must not contain the same detection twice.")
                    .OverridePropertyName("items");
            });
        });
    }
}

/// <summary>Rules for <see cref="FridgeScanStatsQuery"/>.</summary>
public sealed class FridgeScanStatsQueryValidator : AbstractValidator<FridgeScanStatsQuery>
{
    public FridgeScanStatsQueryValidator()
    {
        RuleFor(q => q.Days).InclusiveBetween(1, 90);
        RuleFor(q => q.Top).InclusiveBetween(1, 100);
    }
}
