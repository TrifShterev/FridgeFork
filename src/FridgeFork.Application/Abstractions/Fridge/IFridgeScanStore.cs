using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.Abstractions.Fridge;

/// <summary>
/// SnapMyFridge scan history and quota ledger (<see cref="FridgeScan"/> and <see cref="FridgeScanDetection"/>), plus the
/// transactional confirm into the user's fridge (<c>UserFridgeItems</c>). Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Ownership.</b> Every method that names a scan also takes the owner's <c>userId</c>, which handlers take from the
/// access token, never from the URL or body. Every statement (read, update, delete) must be scoped to that user: a scan id
/// of another user behaves exactly like an id that does not exist. The only exceptions are <see cref="CompleteAsync"/> and
/// <see cref="FailAsync"/>, which receive the id that <see cref="ReserveAsync"/> just returned to the same request, and the
/// whole-table maintenance and reporting methods (<see cref="CountSinceAsync"/>, <see cref="PurgeOlderThanAsync"/>,
/// <see cref="GetStatsAsync"/>).
/// </para>
/// <para>
/// <b>Times</b> are UTC <see cref="DateTime"/>s. Where a method takes a time from the caller, the store uses that value
/// (so quota windows are computed in one place, the handler); otherwise "now" comes from the injected
/// <see cref="TimeProvider"/>, once per call.
/// </para>
/// <para>
/// <b>Images</b> never reach the store: only the SHA-256 of the re-encoded image and its size.
/// </para>
/// <para>
/// <b>Errors.</b> Provider exceptions never escape: a product id that violates a foreign key during
/// <see cref="ConfirmAsync"/> (a product deleted meanwhile; SQL error 547) is thrown as
/// <see cref="Persistence.EntityNotFoundException"/> with nothing written. Writes that take locks run through the EF Core
/// execution strategy so a transient retry repeats the whole unit.
/// </para>
/// </summary>
public interface IFridgeScanStore
{
    /// <summary>
    /// Atomically, per user, either finds an earlier scan to reuse, refuses because the quota of the rolling 24-hour window
    /// is used up, or inserts a
    /// new <see cref="FridgeScanStatus.Processing"/> row. Runs in one transaction that first locks the user's scan rows
    /// (e.g. <c>WITH (UPDLOCK, HOLDLOCK)</c> on the <c>(UserId, CreatedAt)</c> key range, so it also serializes a user with
    /// no rows yet): two parallel requests of one user can never both pass a limit of N when N - 1 are used.
    /// <para>Steps, in this order:</para>
    /// <list type="number">
    /// <item><b>Same Idempotency-Key.</b> When <see cref="ScanReservationRequest.ClientKey"/> is not null and the user has a
    /// scan with that <c>ClientKey</c> (any age, any image):
    /// <list type="bullet">
    /// <item>if that scan is <see cref="FridgeScanStatus.Failed"/>, set its <c>ClientKey</c> to null (the failure stays in the
    /// history; the unique index <c>(UserId, ClientKey)</c> is then free) and continue with step 2 as if no key had
    /// matched;</item>
    /// <item>otherwise return <see cref="ScanReservationKind.Existing"/> with that scan (detections included).</item>
    /// </list></item>
    /// <item><b>Same photo.</b> When the user has a scan with the same <c>ImageSha256</c>, <c>CreatedAt</c> &gt;=
    /// <see cref="ScanReservationRequest.DuplicateSinceUtc"/>, and status <see cref="FridgeScanStatus.Completed"/>,
    /// <see cref="FridgeScanStatus.Confirmed"/>, or <see cref="FridgeScanStatus.Processing"/> with <c>CreatedAt</c> &gt;=
    /// <see cref="ScanReservationRequest.StaleProcessingBeforeUtc"/>: return <see cref="ScanReservationKind.Existing"/>
    /// with the newest such scan. Failed and Discarded scans never match.</item>
    /// <item><b>Quota</b> (only when <see cref="ScanReservationRequest.DailyLimit"/> is not null). Let the <b>counted</b>
    /// scans be the user's scans with <c>CountsTowardQuota</c> = true and <c>CreatedAt</c> &gt;=
    /// <see cref="ScanReservationRequest.WindowStartUtc"/>, not counting <see cref="FridgeScanStatus.Processing"/> rows
    /// created before <see cref="ScanReservationRequest.StaleProcessingBeforeUtc"/> (left behind by a crash), and <c>used</c>
    /// their number. When <c>used</c> &gt;= <c>DailyLimit</c>, return <see cref="ScanReservationKind.QuotaExceeded"/> with
    /// <c>UsedInWindow</c> = <c>used</c> and <c>OldestCountedInWindow</c> = the smallest <c>CreatedAt</c> of the counted
    /// scans, and write nothing.</item>
    /// <item><b>Insert</b> a scan: a new id (<see cref="Guid.CreateVersion7()"/>), the <c>UserId</c>, <c>CreatedAt</c> =
    /// <see cref="ScanReservationRequest.NowUtc"/>, <c>Status</c> = Processing, <c>ImageSha256</c>, <c>ImageWidth</c>,
    /// <c>ImageHeight</c>, <c>ClientKey</c>, <c>CountsTowardQuota</c> = <b>true</b> (a scan in flight holds its quota slot;
    /// <see cref="FailAsync"/> and the poor-photo rule of <see cref="CompleteAsync"/> give it back),
    /// <c>ImageQuality</c> = None, every usage column 0 / null, no detections. Return
    /// <see cref="ScanReservationKind.Reserved"/> with the new id and <c>UsedInWindow</c> = <c>used</c> + 1 (or 0 when
    /// <c>DailyLimit</c> is null; <c>OldestCountedInWindow</c> is then not needed and may be null).</item>
    /// </list>
    /// </summary>
    /// <param name="request">The user, the image fingerprint and the windows (see <see cref="ScanReservationRequest"/>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ScanReservation> ReserveAsync(ScanReservationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the vision result of a <see cref="FridgeScanStatus.Processing"/> scan and marks it
    /// <see cref="FridgeScanStatus.Completed"/>, in one transaction: sets <c>ImageQuality</c>, <c>Model</c>,
    /// <c>FromFallback</c>, <c>PromptTokens</c>, <c>CompletionTokens</c>, <c>CostUsd</c>, <c>LatencyMs</c> and inserts every
    /// <see cref="ScanCompletion.Detections"/> row with the given ids, positions and values (<c>Outcome</c> and
    /// <c>FinalProductId</c> null).
    /// <para>
    /// <b>Poor-photo allowance.</b> When <see cref="ScanCompletion.IsPoorPhoto"/> is true, count the same user's scans with
    /// <c>CreatedAt</c> &gt;= <paramref name="windowStartUtc"/>, status Completed or Confirmed, <c>CountsTowardQuota</c> = false
    /// and <c>ImageQuality</c> other than None (earlier poor photos that were let off). When that count is below
    /// <paramref name="poorPhotoAllowance"/>, set <c>CountsTowardQuota</c> = false on this scan; otherwise it stays true.
    /// When <c>IsPoorPhoto</c> is false, <c>CountsTowardQuota</c> stays true. Take the same per-user lock as
    /// <see cref="ReserveAsync"/> for this count, so two poor photos at once cannot both use the last free slot.
    /// </para>
    /// <para>
    /// The scan is found by <paramref name="scanId"/> alone (the id came from <see cref="ReserveAsync"/> in the same
    /// request). When it does not exist or is no longer Processing, nothing is written and
    /// <see cref="Persistence.EntityNotFoundException"/> is thrown.
    /// </para>
    /// </summary>
    /// <param name="scanId">The scan reserved for this request.</param>
    /// <param name="completion">The result to store.</param>
    /// <param name="poorPhotoAllowance">How many poor photos a user may have let off per rolling 24-hour window (at least 0).</param>
    /// <param name="windowStartUtc">Start of the rolling quota window (now − 24 h).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scan's final <c>CountsTowardQuota</c>.</returns>
    Task<bool> CompleteAsync(
        Guid scanId,
        ScanCompletion completion,
        int poorPhotoAllowance,
        DateTime windowStartUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks a <see cref="FridgeScanStatus.Processing"/> scan <see cref="FridgeScanStatus.Failed"/>: <c>FailureCode</c> =
    /// <paramref name="failureCode"/> (at most 40 ASCII characters), <c>LatencyMs</c> = <paramref name="latencyMs"/>,
    /// <c>CountsTowardQuota</c> = <b>false</b> (a failed scan never uses quota). One statement. Found by
    /// <paramref name="scanId"/> alone (as <see cref="CompleteAsync"/>); a scan that does not exist or is not Processing is
    /// left alone (no exception). Callers pass <see cref="CancellationToken.None"/> when the request itself was cancelled, so
    /// the quota slot is always given back.
    /// </summary>
    /// <param name="scanId">The scan reserved for this request.</param>
    /// <param name="failureCode">A short kebab-case code (<see cref="ScanFailureCodes"/>).</param>
    /// <param name="latencyMs">Milliseconds spent before the failure.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task FailAsync(Guid scanId, string failureCode, int latencyMs, CancellationToken cancellationToken);

    /// <summary>
    /// One of the user's scans with its detections ordered by <c>Position</c>, or null when the user has no scan with that
    /// id (including another user's scan). Any status. Read-only, no tracking.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="scanId">The scan id from the URL.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeScanRecord?> GetAsync(Guid userId, Guid scanId, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the user's scan history: scans with status Completed, Confirmed or Discarded (never Processing or Failed),
    /// newest first (<c>CreatedAt</c> descending, then <c>Id</c> descending), skipping <paramref name="skip"/> and taking at
    /// most <paramref name="take"/>. <see cref="FridgeScanPage.Total"/> is the number of such scans overall. Read-only.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="skip">Rows to skip (at least 0).</param>
    /// <param name="take">Rows to return (1–50).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeScanPage> ListAsync(Guid userId, int skip, int take, CancellationToken cancellationToken);

    /// <summary>
    /// The user's quota usage in the rolling window: <see cref="ScanUsage.UsedInWindow"/> counts exactly as step 3 of
    /// <see cref="ReserveAsync"/> does (<c>CountsTowardQuota</c> = true, <c>CreatedAt</c> &gt;=
    /// <paramref name="windowStartUtc"/>, stale Processing rows left out) and <see cref="ScanUsage.OldestCountedInWindow"/>
    /// is the smallest <c>CreatedAt</c> of those same scans (null when none), so the caller can compute
    /// <c>resetsAt</c> = oldest + 24 h; <see cref="ScanUsage.PoorPhotosLetOff"/> counts as the poor-photo rule of
    /// <see cref="CompleteAsync"/> does. Read-only, no lock.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="windowStartUtc">Start of the rolling quota window (now − 24 h).</param>
    /// <param name="staleProcessingBeforeUtc">Processing rows created before this do not count.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ScanUsage> GetUsageAsync(Guid userId, DateTime windowStartUtc, DateTime staleProcessingBeforeUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Confirms a scan: in <b>one transaction</b>, adds or merges <see cref="ScanConfirmation.Additions"/> into the user's
    /// fridge, records the outcome of every detection and marks the scan Confirmed.
    /// <list type="number">
    /// <item>Lock the user's scan row (<c>UPDLOCK</c>). No such scan for this user: return
    /// <see cref="ConfirmScanStatus.NotFound"/>. Status Confirmed: return <see cref="ConfirmScanStatus.AlreadyConfirmed"/>.
    /// Any status other than Completed: return <see cref="ConfirmScanStatus.NotConfirmable"/>. Nothing is written in these
    /// cases.</item>
    /// <item>Add or merge the additions into <c>UserFridgeItems</c> with <b>exactly</b> the rules, lock and cap of
    /// <see cref="IUserFridgeStore.AddAsync"/> in <see cref="FridgeMergeMode.Replace"/> mode (new product: inserted with the
    /// given quantity or Unspecified, the given expiry, <c>Source</c> = the addition's; existing product: a given quantity
    /// or expiry replaces the stored one, a null one keeps it). When the new products would take the fridge over
    /// <paramref name="fridgeLimit"/>, roll back and return <see cref="ConfirmScanStatus.FridgeFull"/> (counts 0,
    /// <c>FridgeCount</c> = the current count): nothing is written, the scan stays Completed.</item>
    /// <item><b>Never</b> delete a fridge item, and never lower or clear a quantity or an expiry: products that are not in
    /// <see cref="ScanConfirmation.Additions"/> are not touched at all.</item>
    /// <item>For every <see cref="ScanConfirmation.Decisions"/> entry, set that detection's <c>Outcome</c> and
    /// <c>FinalProductId</c> (only detections of this scan; the caller sends one decision per detection).</item>
    /// <item>Set <c>Status</c> = Confirmed and <c>ConfirmedAt</c> = now. Commit and return
    /// <see cref="ConfirmScanStatus.Confirmed"/> with the add counts and the fridge's item count after the commit.</item>
    /// </list>
    /// Two concurrent confirms of the same scan: exactly one returns Confirmed, the other AlreadyConfirmed.
    /// </summary>
    /// <param name="userId">The owner (of the scan and the fridge).</param>
    /// <param name="scanId">The scan id from the URL.</param>
    /// <param name="confirmation">What to add and what the user did with each detection.</param>
    /// <param name="fridgeLimit">The most items the fridge may hold (<c>Fridge:MaxItems</c>, at least 0).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ConfirmScanOutcome> ConfirmAsync(
        Guid userId,
        Guid scanId,
        ScanConfirmation confirmation,
        int fridgeLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one of the user's scans (any status) with its detections. Never touches fridge items. Returns false when the
    /// user has no scan with that id (including another user's scan).
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="scanId">The scan id from the URL.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> DeleteAsync(Guid userId, Guid scanId, CancellationToken cancellationToken);

    /// <summary>
    /// The number of scans of <b>all</b> users created at or after <paramref name="sinceUtc"/>, whatever their status (each
    /// row is one vision request). Used for the monthly cap; served by the <c>CreatedAt</c> index. Read-only.
    /// </summary>
    /// <param name="sinceUtc">Start of the window (the first day of the UTC month).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> CountSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every scan (of all users, any status) created before <paramref name="cutoffUtc"/>, with its detections, in
    /// batches (e.g. 1,000 scans per statement) so the log and locks stay small. Returns the number of scans deleted. Never
    /// touches fridge items.
    /// </summary>
    /// <param name="cutoffUtc">Scans older than this go (now − <c>SnapFridge:HistoryRetentionDays</c>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Admin statistics over the scans created at or after <paramref name="sinceUtc"/> (all users). Read-only.
    /// <list type="bullet">
    /// <item><see cref="FridgeScanStats.Days"/>: one entry per UTC calendar day that has at least one scan, oldest first
    /// (see <see cref="FridgeScanDayStats"/> for each column).</item>
    /// <item><see cref="FridgeScanStats.TopUnmatched"/>: detection labels with <c>MatchKind</c> = None, grouped by the
    /// lower-cased label, the <paramref name="topUnmatched"/> most frequent first (ties by label).</item>
    /// </list>
    /// </summary>
    /// <param name="sinceUtc">Start of the window.</param>
    /// <param name="topUnmatched">How many unmatched labels to return (1–100).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeScanStats> GetStatsAsync(DateTime sinceUtc, int topUnmatched, CancellationToken cancellationToken);
}

/// <summary>Input of <see cref="IFridgeScanStore.ReserveAsync"/>.</summary>
/// <param name="UserId">The owner (from the access token).</param>
/// <param name="ImageSha256">SHA-256 of the re-encoded image, exactly 32 bytes.</param>
/// <param name="ImageWidth">Width of the re-encoded image in px.</param>
/// <param name="ImageHeight">Height of the re-encoded image in px.</param>
/// <param name="ClientKey">The request's <c>Idempotency-Key</c> (1–64 printable ASCII characters), or null.</param>
/// <param name="DailyLimit">The user's limit per rolling 24-hour window, or null for no limit (Premium and above).</param>
/// <param name="NowUtc">The request's "now": <c>CreatedAt</c> of a new scan.</param>
/// <param name="WindowStartUtc">Start of the rolling quota window (now − 24 h).</param>
/// <param name="DuplicateSinceUtc">Same-photo window start (now − 24 h).</param>
/// <param name="StaleProcessingBeforeUtc">Processing rows created before this are treated as abandoned (now − 5 min).</param>
public sealed record ScanReservationRequest(
    Guid UserId,
    byte[] ImageSha256,
    int ImageWidth,
    int ImageHeight,
    string? ClientKey,
    int? DailyLimit,
    DateTime NowUtc,
    DateTime WindowStartUtc,
    DateTime DuplicateSinceUtc,
    DateTime StaleProcessingBeforeUtc);

/// <summary>What <see cref="IFridgeScanStore.ReserveAsync"/> did.</summary>
public enum ScanReservationKind
{
    /// <summary>A new Processing scan was inserted: <see cref="ScanReservation.ScanId"/> is its id.</summary>
    Reserved = 0,

    /// <summary>An earlier scan (same Idempotency-Key, or same photo within 24 h) is reused: <see cref="ScanReservation.Existing"/>.</summary>
    Existing = 1,

    /// <summary>The limit of the rolling window is used up; nothing was written.</summary>
    QuotaExceeded = 2,
}

/// <summary>The outcome of <see cref="IFridgeScanStore.ReserveAsync"/>.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="ScanId">The new scan's id when <see cref="ScanReservationKind.Reserved"/>; the reused scan's id when Existing; <see cref="Guid.Empty"/> otherwise.</param>
/// <param name="Existing">The reused scan (with detections) when <see cref="ScanReservationKind.Existing"/>; otherwise null.</param>
/// <param name="UsedInWindow">Scans counting toward the rolling window's quota after the call (see <see cref="IFridgeScanStore.ReserveAsync"/>); 0 for Existing.</param>
/// <param name="OldestCountedInWindow">For <see cref="ScanReservationKind.QuotaExceeded"/>: the oldest counted scan's <c>CreatedAt</c> (UTC), so the caller can compute <c>resetsAt</c> = oldest + 24 h; null otherwise.</param>
public sealed record ScanReservation(
    ScanReservationKind Kind,
    Guid ScanId,
    FridgeScanRecord? Existing,
    int UsedInWindow,
    DateTime? OldestCountedInWindow = null)
{
    public static ScanReservation Reserved(Guid scanId, int usedInWindow) => new(ScanReservationKind.Reserved, scanId, null, usedInWindow);

    public static ScanReservation Reused(FridgeScanRecord existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return new(ScanReservationKind.Existing, existing.Id, existing, 0);
    }

    public static ScanReservation OverQuota(int usedInWindow, DateTime? oldestCountedInWindow) =>
        new(ScanReservationKind.QuotaExceeded, Guid.Empty, null, usedInWindow, oldestCountedInWindow);
}

/// <summary>The vision result to store (see <see cref="IFridgeScanStore.CompleteAsync"/>).</summary>
/// <param name="ImageQuality">The photo problem the model reported (None when fine).</param>
/// <param name="Model">The model that gave the accepted answer (at most 100 ASCII characters).</param>
/// <param name="FromFallback">True when the fallback model answered.</param>
/// <param name="PromptTokens">Input tokens over every call made.</param>
/// <param name="CompletionTokens">Output tokens over every call made.</param>
/// <param name="CostUsd">Cost in USD when the provider reported it, else null.</param>
/// <param name="LatencyMs">Milliseconds of the vision call.</param>
/// <param name="IsPoorPhoto">True when there are no detections and <paramref name="ImageQuality"/> is not None.</param>
/// <param name="Detections">The detections to insert (already resolved and de-duplicated), in <c>Position</c> order.</param>
public sealed record ScanCompletion(
    ScanImageQuality ImageQuality,
    string Model,
    bool FromFallback,
    int PromptTokens,
    int CompletionTokens,
    decimal? CostUsd,
    int LatencyMs,
    bool IsPoorPhoto,
    IReadOnlyList<NewScanDetection> Detections);

/// <summary>A detection row to insert (see <see cref="FridgeScanDetection"/>).</summary>
/// <param name="Id">The row id, chosen by the handler.</param>
/// <param name="Position">0-based order in the scan.</param>
/// <param name="Label">The model's generic English label (2–60 characters, already validated, plain text).</param>
/// <param name="Category">The model's category.</param>
/// <param name="Confidence">The model's confidence.</param>
/// <param name="Evidence">What the model saw.</param>
/// <param name="VisibleCount">The model's count, 0–20 (0 = not countable or unknown).</param>
/// <param name="MatchKind">How the label matched the catalogue.</param>
/// <param name="ProductId">The best catalogue product, or null when unmatched.</param>
/// <param name="AlternativeProductIds">Up to three other candidates, in rank order (never null).</param>
/// <param name="Review">The review state shown to the user.</param>
public sealed record NewScanDetection(
    Guid Id,
    int Position,
    string Label,
    DetectionCategory Category,
    DetectionConfidence Confidence,
    DetectionEvidence Evidence,
    int VisibleCount,
    DetectionMatchKind MatchKind,
    Guid? ProductId,
    IReadOnlyList<Guid> AlternativeProductIds,
    DetectionReview Review);

/// <summary>A stored scan (see <see cref="IFridgeScanStore.GetAsync"/>).</summary>
/// <param name="Id">The scan id.</param>
/// <param name="UserId">The owner.</param>
/// <param name="CreatedAt">When it was reserved (UTC).</param>
/// <param name="Status">Its status.</param>
/// <param name="ImageQuality">The photo problem the model reported.</param>
/// <param name="CountsTowardQuota">Whether it uses a quota slot.</param>
/// <param name="ConfirmedAt">When it was confirmed (UTC), or null.</param>
/// <param name="Detections">Its detections ordered by <c>Position</c> (empty while Processing or when nothing was found).</param>
public sealed record FridgeScanRecord(
    Guid Id,
    Guid UserId,
    DateTime CreatedAt,
    FridgeScanStatus Status,
    ScanImageQuality ImageQuality,
    bool CountsTowardQuota,
    DateTime? ConfirmedAt,
    IReadOnlyList<ScanDetectionRecord> Detections);

/// <summary>A stored detection (all columns of <see cref="FridgeScanDetection"/> except <c>ScanId</c>).</summary>
public sealed record ScanDetectionRecord(
    Guid Id,
    int Position,
    string Label,
    DetectionCategory Category,
    DetectionConfidence Confidence,
    DetectionEvidence Evidence,
    int VisibleCount,
    DetectionMatchKind MatchKind,
    Guid? ProductId,
    IReadOnlyList<Guid> AlternativeProductIds,
    DetectionReview Review,
    DetectionOutcome? Outcome,
    Guid? FinalProductId);

/// <summary>A page of scan history (see <see cref="IFridgeScanStore.ListAsync"/>).</summary>
/// <param name="Items">The scans on this page.</param>
/// <param name="Total">The number of listed scans overall.</param>
public sealed record FridgeScanPage(IReadOnlyList<FridgeScanSummary> Items, int Total);

/// <summary>One scan in the history list.</summary>
/// <param name="Id">The scan id.</param>
/// <param name="CreatedAt">When it was made (UTC).</param>
/// <param name="Status">Completed, Confirmed or Discarded.</param>
/// <param name="ImageQuality">The photo problem the model reported.</param>
/// <param name="DetectionCount">Number of detections.</param>
/// <param name="AcceptedCount">Detections whose <c>Outcome</c> is Accepted or Edited.</param>
/// <param name="ConfirmedAt">When it was confirmed (UTC), or null.</param>
public sealed record FridgeScanSummary(
    Guid Id,
    DateTime CreatedAt,
    FridgeScanStatus Status,
    ScanImageQuality ImageQuality,
    int DetectionCount,
    int AcceptedCount,
    DateTime? ConfirmedAt);

/// <summary>A user's quota usage (see <see cref="IFridgeScanStore.GetUsageAsync"/>).</summary>
/// <param name="UsedInWindow">Scans counting toward the quota in the rolling 24-hour window.</param>
/// <param name="PoorPhotosLetOff">Poor photos in the window that did not count.</param>
/// <param name="OldestCountedInWindow">The oldest of the counted scans (UTC <c>CreatedAt</c>), or null when <paramref name="UsedInWindow"/> is 0.</param>
public sealed record ScanUsage(int UsedInWindow, int PoorPhotosLetOff, DateTime? OldestCountedInWindow);

/// <summary>Input of <see cref="IFridgeScanStore.ConfirmAsync"/>.</summary>
/// <param name="Additions">The products to add, distinct product ids, each with <c>Source</c> = <c>Scan</c> (may be empty: the user rejected everything).</param>
/// <param name="Decisions">One entry per detection of the scan.</param>
public sealed record ScanConfirmation(IReadOnlyList<FridgeAddition> Additions, IReadOnlyList<DetectionDecision> Decisions);

/// <summary>What the user did with one detection.</summary>
/// <param name="DetectionId">The detection (of the scan being confirmed).</param>
/// <param name="Outcome">Accepted (kept the proposed product), Edited (picked another product) or Rejected (left it out).</param>
/// <param name="FinalProductId">The product added for it; null when Rejected.</param>
public sealed record DetectionDecision(Guid DetectionId, DetectionOutcome Outcome, Guid? FinalProductId);

/// <summary>How <see cref="IFridgeScanStore.ConfirmAsync"/> ended.</summary>
public enum ConfirmScanStatus
{
    Confirmed = 0,
    NotFound = 1,
    AlreadyConfirmed = 2,

    /// <summary>The scan is Processing, Failed or Discarded.</summary>
    NotConfirmable = 3,

    /// <summary>The fridge cap would be exceeded; nothing was written.</summary>
    FridgeFull = 4,
}

/// <summary>The outcome of <see cref="IFridgeScanStore.ConfirmAsync"/>.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Added">New fridge items (Confirmed only).</param>
/// <param name="Updated">Existing items whose quantity or expiry changed (Confirmed only).</param>
/// <param name="Unchanged">Existing items left as they were (Confirmed only).</param>
/// <param name="FridgeCount">Items in the fridge after the call (Confirmed, FridgeFull); 0 otherwise.</param>
public sealed record ConfirmScanOutcome(ConfirmScanStatus Status, int Added, int Updated, int Unchanged, int FridgeCount)
{
    public static ConfirmScanOutcome Of(ConfirmScanStatus status) => new(status, 0, 0, 0, 0);
}

/// <summary>Admin statistics (see <see cref="IFridgeScanStore.GetStatsAsync"/>).</summary>
/// <param name="Days">Per UTC day, oldest first.</param>
/// <param name="TopUnmatched">The most frequent unmatched labels.</param>
public sealed record FridgeScanStats(IReadOnlyList<FridgeScanDayStats> Days, IReadOnlyList<UnmatchedLabelCount> TopUnmatched);

/// <summary>One UTC day of scans.</summary>
/// <param name="Day">The UTC date of <c>CreatedAt</c>.</param>
/// <param name="Scans">All scans that day (any status).</param>
/// <param name="Failed">Scans with status Failed.</param>
/// <param name="FromFallback">Scans with <c>FromFallback</c> = true.</param>
/// <param name="PoorPhotos">Completed or Confirmed scans with no detections and <c>ImageQuality</c> other than None.</param>
/// <param name="Confirmed">Scans with status Confirmed.</param>
/// <param name="CostUsd">Sum of <c>CostUsd</c> (nulls count as 0).</param>
/// <param name="AverageLatencyMs">Average <c>LatencyMs</c> of Completed and Confirmed scans, rounded; 0 when none.</param>
/// <param name="Detections">Detections of the day's Confirmed scans (the ones shown and decided on).</param>
/// <param name="Accepted">Of those, <c>Outcome</c> = Accepted.</param>
/// <param name="Edited">Of those, <c>Outcome</c> = Edited.</param>
/// <param name="Rejected">Of those, <c>Outcome</c> = Rejected.</param>
/// <param name="ReadyShown">Of those, <c>Review</c> = Ready.</param>
/// <param name="ReadyAccepted">Of those, <c>Review</c> = Ready and <c>Outcome</c> = Accepted.</param>
public sealed record FridgeScanDayStats(
    DateOnly Day,
    int Scans,
    int Failed,
    int FromFallback,
    int PoorPhotos,
    int Confirmed,
    decimal CostUsd,
    int AverageLatencyMs,
    int Detections,
    int Accepted,
    int Edited,
    int Rejected,
    int ReadyShown,
    int ReadyAccepted);

/// <summary>An unmatched label and how often it occurred.</summary>
/// <param name="Label">The lower-cased label.</param>
/// <param name="Count">Occurrences in the window.</param>
public sealed record UnmatchedLabelCount(string Label, int Count);

/// <summary>Values of <see cref="FridgeScan.FailureCode"/>.</summary>
public static class ScanFailureCodes
{
    /// <summary>No vision model gave a usable answer (provider error, timeout, invalid output after the fallback).</summary>
    public const string VisionUnavailable = "vision-unavailable";

    /// <summary>The request was cancelled (client gone) while the scan was in flight.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>Any other unexpected error.</summary>
    public const string Error = "error";
}
