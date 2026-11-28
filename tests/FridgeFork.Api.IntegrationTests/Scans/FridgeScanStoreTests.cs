using System.Security.Cryptography;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// <see cref="IFridgeScanStore"/> against SQL Server, called directly with the runtime login (no schema rights): the quota
/// race, the Idempotency-Key, the same-photo rule, stale Processing rows, the poor-photo allowance, the transactional
/// confirm, ownership, cascades, the retention purge and the statistics. The routes are tested through the API in
/// <c>ScanApiTests</c>.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgeScanStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    private SqlServerFixture Database { get; } = database;

    public async ValueTask InitializeAsync()
    {
        await Database.ResetAsync(Token);
        // The runtime login (no schema rights), as the API runs in production. Retry is off: a deadlock or a lost
        // race must surface as a failure here, not be silently retried away (the per-user lock must prevent it).
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(Database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;

        await using var db = Database.CreateDbContext();
        await ShoppingSeed.SeedAsync(db);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- helpers

    private IFridgeScanStore Scans => new FridgeScanStore(_options, TimeProvider.System);

    private IUserFridgeStore Fridge => new UserFridgeStore(_options, TimeProvider.System);

    private static DateTime Now => DateTime.UtcNow;

    private static byte[] Sha(string text) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));

    private async Task<Guid> NewUserAsync()
    {
        await using var db = Database.CreateDbContext();
        var id = Guid.NewGuid();
        var name = id.ToString("N") + "@scan.test";
        db.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = name,
            NormalizedEmail = name.ToUpperInvariant(),
            DisplayName = "Scanner",
            CreatedAt = Now,
        });
        await db.SaveChangesAsync(Token);
        return id;
    }

    private ScanReservationRequest Request(Guid user, byte[] sha, int? limit, string? key = null, DateTime? at = null)
    {
        var now = at ?? Now;
        return new ScanReservationRequest(
            user, sha, 800, 600, key, limit, now, SnapFridgeRules.WindowStart(now), now.AddHours(-24), now.AddMinutes(-5));
    }

    private Task<ScanReservation> ReserveAsync(Guid user, byte[] sha, int? limit = 3, string? key = null, DateTime? at = null) =>
        Scans.ReserveAsync(Request(user, sha, limit, key, at), Token);

    private async Task<Guid> ReservedAsync(Guid user, byte[] sha, int? limit = 3, string? key = null)
    {
        var reservation = await ReserveAsync(user, sha, limit, key);
        reservation.Kind.ShouldBe(ScanReservationKind.Reserved);
        return reservation.ScanId;
    }

    private static NewScanDetection Detection(
        Guid? product,
        int position = 0,
        string label = "milk",
        DetectionMatchKind kind = DetectionMatchKind.Exact,
        DetectionReview review = DetectionReview.Ready,
        IReadOnlyList<Guid>? alternatives = null,
        int count = 0) =>
        new(
            Guid.CreateVersion7(),
            position,
            label,
            DetectionCategory.DairyAndEggs,
            DetectionConfidence.High,
            DetectionEvidence.ItemVisible,
            count,
            product is null ? DetectionMatchKind.None : kind,
            product,
            alternatives ?? [],
            product is null ? DetectionReview.Unmatched : review);

    /// <summary>A stored detection row, as the confirm leaves it when <paramref name="outcome"/> is given.</summary>
    private static FridgeScanDetection Row(
        Guid? product,
        int position = 0,
        string label = "milk",
        DetectionMatchKind kind = DetectionMatchKind.Exact,
        DetectionReview review = DetectionReview.Ready,
        DetectionOutcome? outcome = null,
        Guid[]? alternatives = null,
        int count = 0) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Position = position,
            Label = label,
            Category = DetectionCategory.DairyAndEggs,
            Confidence = DetectionConfidence.High,
            Evidence = DetectionEvidence.ItemVisible,
            VisibleCount = count,
            MatchKind = product is null ? DetectionMatchKind.None : kind,
            ProductId = product,
            AlternativeProductIds = [.. alternatives ?? []],
            Review = product is null ? DetectionReview.Unmatched : review,
            Outcome = outcome,
            FinalProductId = outcome == DetectionOutcome.Rejected ? null : product,
        };

    private static ScanCompletion Completed(params NewScanDetection[] detections) =>
        new(ScanImageQuality.None, "google/gemini-3.5-flash-lite", false, 1200, 80, 0.00068m, 850, false, detections);

    private static ScanCompletion PoorPhoto(ScanImageQuality quality = ScanImageQuality.TooDark) =>
        new(quality, "google/gemini-3.5-flash-lite", false, 900, 10, 0.0005m, 700, true, []);

    private Task<bool> CompleteAsync(Guid scanId, ScanCompletion completion, int allowance = 3, DateTime? windowStart = null) =>
        Scans.CompleteAsync(scanId, completion, allowance, windowStart ?? SnapFridgeRules.WindowStart(Now), Token);

    private async Task<FridgeScanRecord> RecordAsync(Guid user, Guid scanId)
    {
        var record = await Scans.GetAsync(user, scanId, Token);
        return record.ShouldNotBeNull();
    }

    private static FridgeAddition Added(Guid product, Quantity? quantity = null, DateOnly? expires = null) =>
        new(product, quantity, expires, FridgeItemSource.Scan);

    private async Task<IReadOnlyList<FridgeItemRecord>> FridgeOf(Guid user) => await Fridge.ListAsync(user, Token);

    /// <summary>Inserts a scan straight into the table (for a backdated or a Discarded row the store API cannot create).</summary>
    private async Task<Guid> InsertScanAsync(
        Guid user,
        FridgeScanStatus status,
        DateTime createdAt,
        byte[]? sha = null,
        bool countsTowardQuota = true,
        ScanImageQuality quality = ScanImageQuality.None,
        string? clientKey = null,
        decimal? cost = null,
        bool fromFallback = false,
        int latencyMs = 0,
        DateTime? confirmedAt = null,
        params FridgeScanDetection[] detections)
    {
        var scan = new FridgeScan
        {
            Id = Guid.CreateVersion7(),
            UserId = user,
            CreatedAt = createdAt,
            Status = status,
            ImageSha256 = sha ?? Sha(Guid.NewGuid().ToString()),
            ImageWidth = 800,
            ImageHeight = 600,
            ImageQuality = quality,
            Model = "google/gemini-3.5-flash-lite",
            FromFallback = fromFallback,
            PromptTokens = 1000,
            CompletionTokens = 80,
            CostUsd = cost,
            LatencyMs = latencyMs,
            CountsTowardQuota = countsTowardQuota,
            ClientKey = clientKey,
            ConfirmedAt = confirmedAt,
            FailureCode = status == FridgeScanStatus.Failed ? ScanFailureCodes.VisionUnavailable : null,
        };

        foreach (var detection in detections)
        {
            detection.ScanId = scan.Id;
            scan.Detections.Add(detection);
        }

        await using var db = Database.CreateDbContext();
        db.FridgeScans.Add(scan);
        await db.SaveChangesAsync(Token);
        return scan.Id;
    }

    private async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private static bool IsForeignKeyViolation(Exception ex) =>
        ex is SqlException { Number: 547 } || ex.InnerException is SqlException { Number: 547 };

    // ---------------------------------------------------------------- 1. the quota race

    [Fact]
    public async Task TwoUsedOfThree_FiveParallelScans_OneIsReserved_TheRestAreOverQuota()
    {
        var user = await NewUserAsync();
        await ReservedAsync(user, Sha("a"));
        await ReservedAsync(user, Sha("b"));

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => ReserveAsync(user, Sha("p" + i), limit: 3)));

        answers.Count(a => a.Kind == ScanReservationKind.Reserved).ShouldBe(1);
        answers.Count(a => a.Kind == ScanReservationKind.QuotaExceeded).ShouldBe(4);
        (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == user, Token))).ShouldBe(3);
    }

    [Fact]
    public async Task AUserWithNoRows_FiveParallelScansWithLimitOne_OneIsReserved()
    {
        // The range lock also serialises a user who has no scan rows yet.
        var user = await NewUserAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => ReserveAsync(user, Sha("n" + i), limit: 1)));

        answers.Count(a => a.Kind == ScanReservationKind.Reserved).ShouldBe(1);
        answers.Count(a => a.Kind == ScanReservationKind.QuotaExceeded).ShouldBe(4);
    }

    [Fact]
    public async Task WithNoDailyLimit_TheReservationReportsZeroUsed_AndAlwaysReserves()
    {
        var user = await NewUserAsync();

        var first = await ReserveAsync(user, Sha("x"), limit: null);
        var second = await ReserveAsync(user, Sha("y"), limit: null);

        first.Kind.ShouldBe(ScanReservationKind.Reserved);
        first.UsedInWindow.ShouldBe(0);
        second.Kind.ShouldBe(ScanReservationKind.Reserved);
    }

    // ---------------------------------------------------------------- 2. the Idempotency-Key

    [Fact]
    public async Task AReusedClientKey_ReturnsTheExistingScan_WithoutANewRow()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("first"), key: "k-1");

        var again = await ReserveAsync(user, Sha("a different photo"), key: "k-1");

        again.Kind.ShouldBe(ScanReservationKind.Existing);
        again.ScanId.ShouldBe(id);
        (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == user, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task AFailedScansKey_IsReleased_SoANewScanCanUseIt()
    {
        var user = await NewUserAsync();
        var failed = await ReservedAsync(user, Sha("bad"), key: "k-2");
        await Scans.FailAsync(failed, ScanFailureCodes.VisionUnavailable, 300, Token);

        var reserved = await ReserveAsync(user, Sha("good"), key: "k-2");

        reserved.Kind.ShouldBe(ScanReservationKind.Reserved);
        reserved.ScanId.ShouldNotBe(failed);
        var oldKey = await WithDbAsync(db => db.FridgeScans.Where(s => s.Id == failed).Select(s => s.ClientKey).SingleAsync(Token));
        oldKey.ShouldBeNull();
    }

    [Fact]
    public async Task TheSameKey_UnderTwoDifferentUsers_IsFine()
    {
        var alice = await NewUserAsync();
        var bob = await NewUserAsync();

        var a = await ReserveAsync(alice, Sha("shared"), key: "same-key");
        var b = await ReserveAsync(bob, Sha("shared"), key: "same-key");

        a.Kind.ShouldBe(ScanReservationKind.Reserved);
        b.Kind.ShouldBe(ScanReservationKind.Reserved);
        b.ScanId.ShouldNotBe(a.ScanId);
    }

    // ---------------------------------------------------------------- 3. the same photo

    [Fact]
    public async Task ACompletedScan_IsReturnedForTheSamePhoto()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("photo"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var again = await ReserveAsync(user, Sha("photo"));

        again.Kind.ShouldBe(ScanReservationKind.Existing);
        again.ScanId.ShouldBe(id);
        again.Existing!.Detections.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AConfirmedScan_IsReturnedForTheSamePhoto()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("confirmed-photo"));
        await CompleteAsync(id, Completed());
        await Scans.ConfirmAsync(user, id, new ScanConfirmation([], []), 100, Token);

        var again = await ReserveAsync(user, Sha("confirmed-photo"));

        again.Kind.ShouldBe(ScanReservationKind.Existing);
        again.ScanId.ShouldBe(id);
    }

    [Fact]
    public async Task AFreshProcessingScan_IsReturnedForTheSamePhoto()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("in-flight"));

        var again = await ReserveAsync(user, Sha("in-flight"));

        again.Kind.ShouldBe(ScanReservationKind.Existing);
        again.ScanId.ShouldBe(id);
    }

    [Fact]
    public async Task AFailedScan_IsNotMatched_SoTheSamePhotoIsAnalysedAgain()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("failing"));
        await Scans.FailAsync(id, ScanFailureCodes.VisionUnavailable, 100, Token);

        var again = await ReserveAsync(user, Sha("failing"));

        again.Kind.ShouldBe(ScanReservationKind.Reserved);
    }

    [Fact]
    public async Task ADiscardedScan_IsNotMatched()
    {
        var user = await NewUserAsync();
        await InsertScanAsync(user, FridgeScanStatus.Discarded, Now, sha: Sha("discarded"), countsTowardQuota: true);

        var reserved = await ReserveAsync(user, Sha("discarded"));

        reserved.Kind.ShouldBe(ScanReservationKind.Reserved);
    }

    [Fact]
    public async Task AScanOlderThanTheDuplicateWindow_IsNotMatched_ButOneWithinItIs()
    {
        var user = await NewUserAsync();
        await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddHours(-25), sha: Sha("old"));
        await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddHours(-23), sha: Sha("recent"));

        (await ReserveAsync(user, Sha("old"), limit: null)).Kind.ShouldBe(ScanReservationKind.Reserved);
        (await ReserveAsync(user, Sha("recent"), limit: null)).Kind.ShouldBe(ScanReservationKind.Existing);
    }

    [Fact]
    public async Task WhenSeveralMatch_TheNewestIsReturned()
    {
        var user = await NewUserAsync();
        var older = await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddHours(-3), sha: Sha("twice"));
        var newer = await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddHours(-2), sha: Sha("twice"));

        var again = await ReserveAsync(user, Sha("twice"), limit: null);

        again.Kind.ShouldBe(ScanReservationKind.Existing);
        again.ScanId.ShouldBe(newer);
        again.ScanId.ShouldNotBe(older);
    }

    // ---------------------------------------------------------------- 4. stale Processing rows

    [Fact]
    public async Task AStaleProcessingScan_IsNeitherCountedNorMatched()
    {
        var user = await NewUserAsync();
        await InsertScanAsync(user, FridgeScanStatus.Processing, Now.AddMinutes(-10), sha: Sha("abandoned"));

        var usage = await Scans.GetUsageAsync(user, SnapFridgeRules.WindowStart(Now), Now.AddMinutes(-5), Token);
        var again = await ReserveAsync(user, Sha("abandoned"), limit: 1);

        usage.UsedInWindow.ShouldBe(0);
        again.Kind.ShouldBe(ScanReservationKind.Reserved);
        again.UsedInWindow.ShouldBe(1);
    }

    [Fact]
    public async Task AFreshProcessingScan_IsCounted()
    {
        var user = await NewUserAsync();
        await InsertScanAsync(user, FridgeScanStatus.Processing, Now.AddMinutes(-2), sha: Sha("live"));

        var usage = await Scans.GetUsageAsync(user, SnapFridgeRules.WindowStart(Now), Now.AddMinutes(-5), Token);

        usage.UsedInWindow.ShouldBe(1);
    }

    // ---------------------------------------------------------------- 5. the poor-photo allowance

    [Fact]
    public async Task ThePoorPhotoAllowance_LetsTheFirstPoorPhotosOff_ThenTheyCount()
    {
        var user = await NewUserAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await ReservedAsync(user, Sha("poor" + i), limit: null));
        }

        var counted = new List<bool>();
        foreach (var id in ids)
        {
            counted.Add(await CompleteAsync(id, PoorPhoto(), allowance: 2));
        }

        counted.ShouldBe([false, false, true, true]);
        var usage = await Scans.GetUsageAsync(user, SnapFridgeRules.WindowStart(Now), Now.AddMinutes(-5), Token);
        usage.PoorPhotosLetOff.ShouldBe(2);
        usage.UsedInWindow.ShouldBe(2);
    }

    [Fact]
    public async Task TwoParallelPoorPhotos_CompetingForTheLastSlot_OnlyOneIsLetOff()
    {
        var user = await NewUserAsync();
        var first = await ReservedAsync(user, Sha("p-first"), limit: null);
        var second = await ReservedAsync(user, Sha("p-second"), limit: null);

        var counted = await Task.WhenAll(
            CompleteAsync(first, PoorPhoto(), allowance: 1),
            CompleteAsync(second, PoorPhoto(), allowance: 1));

        counted.Count(c => !c).ShouldBe(1, "exactly one poor photo may be let off");
        counted.Count(c => c).ShouldBe(1);
    }

    [Fact]
    public async Task CompletingAMissingScan_ThrowsAndWritesNothing()
    {
        var user = await NewUserAsync();

        await Should.ThrowAsync<EntityNotFoundException>(() => CompleteAsync(Guid.NewGuid(), Completed(Detection(ShoppingSeed.Milk))));

        (await WithDbAsync(db => db.FridgeScanDetections.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task CompletingAScanThatIsNoLongerProcessing_ThrowsAndWritesNothingMore()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("done-once"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        await Should.ThrowAsync<EntityNotFoundException>(() => CompleteAsync(id, Completed(Detection(ShoppingSeed.Egg), Detection(ShoppingSeed.Salt))));

        (await WithDbAsync(db => db.FridgeScanDetections.CountAsync(d => d.ScanId == id, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task DetectionOrderIsKept_AndAlternativesRoundTrip_ZeroOneAndThreeIds()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("order"));
        var alternatives = new[] { ShoppingSeed.Flour, ShoppingSeed.Sugar, ShoppingSeed.Basil };
        await CompleteAsync(
            id,
            Completed(
                Detection(ShoppingSeed.Egg, position: 0, label: "egg", alternatives: []),
                Detection(ShoppingSeed.Tomato, position: 1, label: "tomato", alternatives: [ShoppingSeed.Salt]),
                Detection(ShoppingSeed.Milk, position: 2, label: "milk", alternatives: alternatives)));

        var record = await RecordAsync(user, id);

        record.Detections.Select(d => d.Position).ShouldBe([0, 1, 2]);
        record.Detections.Select(d => d.Label).ShouldBe(["egg", "tomato", "milk"]);
        record.Detections[0].AlternativeProductIds.ShouldBeEmpty();
        record.Detections[1].AlternativeProductIds.ShouldBe([ShoppingSeed.Salt]);
        record.Detections[2].AlternativeProductIds.ShouldBe(alternatives);
    }

    // ---------------------------------------------------------------- 6. fail

    [Fact]
    public async Task Fail_MarksTheScanFailed_AndGivesTheSlotBack()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("to-fail"), limit: 1);

        await Scans.FailAsync(id, ScanFailureCodes.VisionUnavailable, 1234, Token);

        var record = await RecordAsync(user, id);
        record.Status.ShouldBe(FridgeScanStatus.Failed);
        record.CountsTowardQuota.ShouldBeFalse();
        var row = await WithDbAsync(db => db.FridgeScans.AsNoTracking().SingleAsync(s => s.Id == id, Token));
        row.FailureCode.ShouldBe(ScanFailureCodes.VisionUnavailable);
        row.LatencyMs.ShouldBe(1234);
        (await Scans.GetUsageAsync(user, SnapFridgeRules.WindowStart(Now), Now.AddMinutes(-5), Token)).UsedInWindow.ShouldBe(0);
    }

    [Fact]
    public async Task Fail_TruncatesALongCodeToFortyCharacters()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("long-code"));

        await Scans.FailAsync(id, new string('e', 50), 10, Token);

        var code = await WithDbAsync(db => db.FridgeScans.Where(s => s.Id == id).Select(s => s.FailureCode).SingleAsync(Token));
        code!.Length.ShouldBe(40);
    }

    [Fact]
    public async Task Fail_LeavesACompletedScanAlone_AndNeverThrows()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("completed-then-fail"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        await Scans.FailAsync(id, ScanFailureCodes.Error, 5, Token);
        await Scans.FailAsync(Guid.NewGuid(), ScanFailureCodes.Error, 5, Token);

        (await RecordAsync(user, id)).Status.ShouldBe(FridgeScanStatus.Completed);
    }

    // ---------------------------------------------------------------- 7. confirm

    [Fact]
    public async Task Confirm_AddsTheListedItems_AndLeavesEveryOtherFridgeItemAlone()
    {
        var user = await NewUserAsync();
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram))], 100, FridgeMergeMode.Replace, Token);
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Salt)], 100, FridgeMergeMode.Replace, Token);
        var id = await ReservedAsync(user, Sha("confirm-add"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Egg, count: 6)));

        var outcome = await Scans.ConfirmAsync(
            user,
            id,
            new ScanConfirmation([Added(ShoppingSeed.Egg, Quantity.Of(6, Unit.Piece))], [new DetectionDecision((await RecordAsync(user, id)).Detections[0].Id, DetectionOutcome.Accepted, ShoppingSeed.Egg)]),
            100,
            Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        outcome.Added.ShouldBe(1);
        outcome.FridgeCount.ShouldBe(3);
        var fridge = await FridgeOf(user);
        fridge.Single(i => i.ProductId == ShoppingSeed.Tomato).Quantity.Amount.ShouldBe(200m);
        fridge.Single(i => i.ProductId == ShoppingSeed.Salt).Quantity.Unit.ShouldBe(Unit.Unspecified);
    }

    [Fact]
    public async Task Confirm_KeepsAnExistingItemsQuantity_WhenTheAdditionHasNone_AndReplacesItWhenItHasOne()
    {
        var user = await NewUserAsync();
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Milk, Quantity.Of(1, Unit.Litre))], 100, FridgeMergeMode.Replace, Token);
        var id = await ReservedAsync(user, Sha("merge-quantity"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var kept = await Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token);

        kept.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        kept.Unchanged.ShouldBe(1);
        kept.Updated.ShouldBe(0);
        (await FridgeOf(user)).Single().Quantity.Amount.ShouldBe(1m);

        var second = await ReservedAsync(user, Sha("merge-quantity-2"));
        await CompleteAsync(second, Completed(Detection(ShoppingSeed.Milk)));
        var replaced = await Scans.ConfirmAsync(user, second, new ScanConfirmation([Added(ShoppingSeed.Milk, Quantity.Of(2, Unit.Litre))], []), 100, Token);

        replaced.Updated.ShouldBe(1);
        (await FridgeOf(user)).Single().Quantity.Amount.ShouldBe(2m);
    }

    [Fact]
    public async Task Confirm_RecordsEveryDetectionsOutcome_AndTheProductFinallyChosen()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("outcomes"));
        await CompleteAsync(id, Completed(
            Detection(ShoppingSeed.Milk, position: 0, label: "milk"),
            Detection(ShoppingSeed.Tomato, position: 1, label: "tomato"),
            Detection(ShoppingSeed.Egg, position: 2, label: "egg")));
        var detections = (await RecordAsync(user, id)).Detections;

        var outcome = await Scans.ConfirmAsync(
            user,
            id,
            new ScanConfirmation(
                [Added(ShoppingSeed.Milk), Added(ShoppingSeed.Basil)],
                [
                    new DetectionDecision(detections[0].Id, DetectionOutcome.Accepted, ShoppingSeed.Milk),
                    new DetectionDecision(detections[1].Id, DetectionOutcome.Edited, ShoppingSeed.Basil),
                    new DetectionDecision(detections[2].Id, DetectionOutcome.Rejected, null),
                ]),
            100,
            Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        var record = await RecordAsync(user, id);
        record.Status.ShouldBe(FridgeScanStatus.Confirmed);
        record.ConfirmedAt.ShouldNotBeNull();
        record.Detections[0].Outcome.ShouldBe(DetectionOutcome.Accepted);
        record.Detections[0].FinalProductId.ShouldBe(ShoppingSeed.Milk);
        record.Detections[1].Outcome.ShouldBe(DetectionOutcome.Edited);
        record.Detections[1].FinalProductId.ShouldBe(ShoppingSeed.Basil);
        record.Detections[2].Outcome.ShouldBe(DetectionOutcome.Rejected);
        record.Detections[2].FinalProductId.ShouldBeNull();
    }

    [Fact]
    public async Task ConfirmingTwice_GivesOneConfirmed_AndOneAlreadyConfirmed()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("twice"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var first = await Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token);
        var second = await Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Egg)], []), 100, Token);

        first.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        second.Status.ShouldBe(ConfirmScanStatus.AlreadyConfirmed);
        (await FridgeOf(user)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task TwoParallelConfirms_GiveExactlyOneConfirmed()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("parallel-confirm"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var answers = await Task.WhenAll(
            Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token),
            Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token));

        answers.Count(a => a.Status == ConfirmScanStatus.Confirmed).ShouldBe(1);
        answers.Count(a => a.Status == ConfirmScanStatus.AlreadyConfirmed).ShouldBe(1);
        (await FridgeOf(user)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ConfirmingAProcessingOrFailedScan_IsNotConfirmable_AndWritesNothing()
    {
        var user = await NewUserAsync();
        var processing = await ReservedAsync(user, Sha("still-going"));
        var failed = await ReservedAsync(user, Sha("broke"));
        await Scans.FailAsync(failed, ScanFailureCodes.VisionUnavailable, 1, Token);

        var onProcessing = await Scans.ConfirmAsync(user, processing, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token);
        var onFailed = await Scans.ConfirmAsync(user, failed, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token);

        onProcessing.Status.ShouldBe(ConfirmScanStatus.NotConfirmable);
        onFailed.Status.ShouldBe(ConfirmScanStatus.NotConfirmable);
        (await FridgeOf(user)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ConfirmingAnotherUsersScan_IsNotFound_AndWritesNothing()
    {
        var owner = await NewUserAsync();
        var intruder = await NewUserAsync();
        var id = await ReservedAsync(owner, Sha("mine"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var outcome = await Scans.ConfirmAsync(intruder, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 100, Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.NotFound);
        (await FridgeOf(intruder)).ShouldBeEmpty();
        (await RecordAsync(owner, id)).Status.ShouldBe(FridgeScanStatus.Completed);
    }

    [Fact]
    public async Task AnEmptyConfirm_StillMarksTheScanConfirmed()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("rejected-all"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var outcome = await Scans.ConfirmAsync(user, id, new ScanConfirmation([], []), 100, Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        outcome.Added.ShouldBe(0);
        (await RecordAsync(user, id)).Status.ShouldBe(FridgeScanStatus.Confirmed);
    }

    // ---------------------------------------------------------------- 8. the cap

    [Fact]
    public async Task AFullFridge_RefusesNewProducts_WritesNothing_AndTheScanStaysCompleted()
    {
        var user = await NewUserAsync();
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Tomato), Added(ShoppingSeed.Salt)], 2, FridgeMergeMode.Replace, Token);
        var id = await ReservedAsync(user, Sha("full"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var outcome = await Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk)], []), 2, Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.FridgeFull);
        outcome.FridgeCount.ShouldBe(2);
        outcome.Added.ShouldBe(0);
        (await FridgeOf(user)).Count.ShouldBe(2);
        (await RecordAsync(user, id)).Status.ShouldBe(FridgeScanStatus.Completed);
    }

    [Fact]
    public async Task AFullFridge_StillAcceptsItemsAlreadyInIt()
    {
        var user = await NewUserAsync();
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Tomato), Added(ShoppingSeed.Salt)], 2, FridgeMergeMode.Replace, Token);
        var id = await ReservedAsync(user, Sha("full-merge"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Tomato)));

        var outcome = await Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Tomato)], []), 2, Token);

        outcome.Status.ShouldBe(ConfirmScanStatus.Confirmed);
        outcome.Unchanged.ShouldBe(1);
        outcome.FridgeCount.ShouldBe(2);
    }

    // ---------------------------------------------------------------- 9. unknown products

    [Fact]
    public async Task AnUnknownProduct_ThrowsEntityNotFound_AndWritesNothing()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("ghost"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));
        var ghost = Guid.NewGuid();

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            Scans.ConfirmAsync(user, id, new ScanConfirmation([Added(ShoppingSeed.Milk), Added(ghost)], []), 100, Token));

        (await FridgeOf(user)).ShouldBeEmpty();
        (await RecordAsync(user, id)).Status.ShouldBe(FridgeScanStatus.Completed);
    }

    // ---------------------------------------------------------------- 10. ownership, listing and deleting

    [Fact]
    public async Task EveryRead_IsScopedToTheOwner()
    {
        var owner = await NewUserAsync();
        var other = await NewUserAsync();
        var id = await ReservedAsync(owner, Sha("owned"));

        (await Scans.GetAsync(other, id, Token)).ShouldBeNull();
        (await Scans.GetAsync(owner, id, Token)).ShouldNotBeNull();
        (await Scans.ListAsync(other, 0, 10, Token)).Total.ShouldBe(0);
        (await Scans.DeleteAsync(other, id, Token)).ShouldBeFalse();
        (await RecordAsync(owner, id)).Id.ShouldBe(id);
    }

    [Fact]
    public async Task TheHistoryList_ShowsOnlyCompletedConfirmedAndDiscarded_NewestFirst_WithCounts()
    {
        var user = await NewUserAsync();
        var now = Now;
        await InsertScanAsync(user, FridgeScanStatus.Completed, now.AddHours(-3), detections:
        [
            Row(ShoppingSeed.Milk),
            Row(ShoppingSeed.Egg, position: 1, label: "egg"),
        ]);
        await InsertScanAsync(user, FridgeScanStatus.Confirmed, now.AddHours(-2), confirmedAt: now.AddHours(-2), detections:
        [
            Row(ShoppingSeed.Milk, outcome: DetectionOutcome.Accepted),
            Row(ShoppingSeed.Egg, position: 1, label: "egg", outcome: DetectionOutcome.Edited),
            Row(ShoppingSeed.Salt, position: 2, label: "salt", outcome: DetectionOutcome.Rejected),
        ]);
        await InsertScanAsync(user, FridgeScanStatus.Discarded, now.AddHours(-1));
        await InsertScanAsync(user, FridgeScanStatus.Failed, now.AddMinutes(-30));
        await InsertScanAsync(user, FridgeScanStatus.Processing, now.AddMinutes(-1));
        await InsertScanAsync(user, FridgeScanStatus.Completed, now.AddHours(-4));

        var page = await Scans.ListAsync(user, 0, 10, Token);

        page.Total.ShouldBe(4);
        page.Items.Select(s => s.Status).ShouldBe([FridgeScanStatus.Discarded, FridgeScanStatus.Confirmed, FridgeScanStatus.Completed, FridgeScanStatus.Completed]);
        var confirmed = page.Items[1];
        confirmed.DetectionCount.ShouldBe(3);
        confirmed.AcceptedCount.ShouldBe(2);
    }

    [Fact]
    public async Task TheHistoryList_PagesWithSkipAndTake_AndKeepsTheTotal()
    {
        var user = await NewUserAsync();
        for (var i = 0; i < 3; i++)
        {
            await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddHours(-i - 1));
        }

        var second = await Scans.ListAsync(user, 1, 1, Token);

        second.Total.ShouldBe(3);
        second.Items.Count.ShouldBe(1);
        second.Items[0].CreatedAt.ShouldBeLessThan(Now.AddHours(-1).AddSeconds(1));
    }

    [Fact]
    public async Task DeletingAScan_RemovesItsDetections_AndNeverTouchesTheFridge()
    {
        var user = await NewUserAsync();
        await Fridge.AddAsync(user, [Added(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram))], 100, FridgeMergeMode.Replace, Token);
        var id = await ReservedAsync(user, Sha("deleted"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk), Detection(ShoppingSeed.Egg, position: 1, label: "egg")));

        (await Scans.DeleteAsync(user, id, Token)).ShouldBeTrue();

        (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.Id == id, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.FridgeScanDetections.CountAsync(d => d.ScanId == id, Token))).ShouldBe(0);
        var fridge = await FridgeOf(user);
        fridge.Single().Quantity.Amount.ShouldBe(200m);
    }

    // ---------------------------------------------------------------- 11. cascades

    [Fact]
    public async Task DeletingAUser_RemovesTheirScansAndDetections()
    {
        var user = await NewUserAsync();
        var keep = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("gone"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));
        await ReservedAsync(keep, Sha("stays"));

        await WithDbAsync(db => db.Users.Where(u => u.Id == user).ExecuteDeleteAsync(Token));

        (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == user, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.FridgeScanDetections.CountAsync(d => d.ScanId == id, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == keep, Token))).ShouldBe(1);
    }

    [Fact]
    public async Task ACatalogueProductWithScanHistory_CannotBeDeleted()
    {
        var user = await NewUserAsync();
        var id = await ReservedAsync(user, Sha("history"));
        await CompleteAsync(id, Completed(Detection(ShoppingSeed.Milk)));

        var ex = await Should.ThrowAsync<Exception>(() =>
            WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Milk).ExecuteDeleteAsync(Token)));

        IsForeignKeyViolation(ex).ShouldBeTrue(ex.ToString());
        (await WithDbAsync(db => db.Products.CountAsync(p => p.Id == ShoppingSeed.Milk, Token))).ShouldBe(1);
    }

    // ---------------------------------------------------------------- 11b. mixed parallel work for one user (D1 follow-up)

    [Fact]
    public async Task MixedParallelWork_ForOneUser_ReserveComplete_ConfirmAndFridgeAdd_NoDeadlock_CountsExact()
    {
        // Each round: a new user, a poor photo waiting to be completed, a Completed scan waiting to be confirmed, and
        // then a Reserve, a poor-photo Complete, a Confirm and a fridge AddAsync started together on the same user.
        // Retry is off, so a deadlock victim would fail the round instead of being retried.
        for (var round = 0; round < 5; round++)
        {
            var user = await NewUserAsync();
            var poor = await ReservedAsync(user, Sha($"mixed-poor-{round}"), limit: null);
            var toConfirm = await ReservedAsync(user, Sha($"mixed-confirm-{round}"), limit: null);
            await CompleteAsync(toConfirm, Completed(Detection(ShoppingSeed.Egg)));
            var detectionId = (await RecordAsync(user, toConfirm)).Detections[0].Id;

            var reserve = ReserveAsync(user, Sha($"mixed-new-{round}"), limit: 100);
            var complete = CompleteAsync(poor, PoorPhoto(), allowance: 3);
            var confirm = Scans.ConfirmAsync(
                user,
                toConfirm,
                new ScanConfirmation([Added(ShoppingSeed.Egg, Quantity.Of(6, Unit.Piece))], [new DetectionDecision(detectionId, DetectionOutcome.Accepted, ShoppingSeed.Egg)]),
                100,
                Token);
            var add = Fridge.AddAsync(user, [Added(ShoppingSeed.Tomato, Quantity.Of(200, Unit.Gram))], 100, FridgeMergeMode.Replace, Token);

            await Task.WhenAll(reserve, complete, confirm, add);
            var reservation = await reserve;
            var counted = await complete;
            var confirmed = await confirm;
            var added = await add;

            reservation.Kind.ShouldBe(ScanReservationKind.Reserved, $"round {round}");
            counted.ShouldBeFalse($"round {round}: the first poor photo is let off");
            confirmed.Status.ShouldBe(ConfirmScanStatus.Confirmed, $"round {round}");
            confirmed.Added.ShouldBe(1);
            added.LimitReached.ShouldBeFalse();
            added.Added.ShouldBe(1);

            (await RecordAsync(user, poor)).Status.ShouldBe(FridgeScanStatus.Completed);
            (await RecordAsync(user, toConfirm)).Status.ShouldBe(FridgeScanStatus.Confirmed);
            (await RecordAsync(user, reservation.ScanId)).Status.ShouldBe(FridgeScanStatus.Processing);

            var fridge = await FridgeOf(user);
            fridge.Count.ShouldBe(2, $"round {round}: Egg from the confirm and Tomato from the add, nothing else");
            fridge.Single(i => i.ProductId == ShoppingSeed.Egg).Quantity.Amount.ShouldBe(6m);
            fridge.Single(i => i.ProductId == ShoppingSeed.Tomato).Quantity.Amount.ShouldBe(200m);

            (await WithDbAsync(db => db.FridgeScans.CountAsync(s => s.UserId == user, Token))).ShouldBe(3, $"round {round}");
            var usage = await Scans.GetUsageAsync(user, SnapFridgeRules.WindowStart(Now), Now.AddMinutes(-5), Token);
            usage.UsedInWindow.ShouldBe(2, "the Completed-then-confirmed scan and the new Processing scan count; the let-off poor photo does not");
        }
    }

    // ---------------------------------------------------------------- 12. the retention purge and the monthly count

    [Fact]
    public async Task ThePurge_WorksAcrossSeveralBatches_AndCountSinceIsExact()
    {
        var user = await NewUserAsync();
        var old = Now.AddDays(-100);
        var rows = Enumerable.Range(0, 2_500).Select(i => new FridgeScan
        {
            Id = Guid.CreateVersion7(),
            UserId = user,
            CreatedAt = old.AddSeconds(i),
            Status = FridgeScanStatus.Completed,
            ImageSha256 = Sha("bulk" + i),
            ImageQuality = ScanImageQuality.None,
            CountsTowardQuota = true,
        }).ToList();
        for (var i = 0; i < 5; i++)
        {
            await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddMinutes(-i));
        }

        await using (var db = Database.CreateDbContext())
        {
            db.FridgeScans.AddRange(rows);
            await db.SaveChangesAsync(Token);
        }

        (await Scans.CountSinceAsync(Now.AddDays(-200), Token)).ShouldBe(2_505);

        var purged = await Scans.PurgeOlderThanAsync(Now.AddDays(-90), Token);

        purged.ShouldBe(2_500);
        (await Scans.CountSinceAsync(Now.AddDays(-200), Token)).ShouldBe(5);
    }

    [Fact]
    public async Task CountSince_CountsEveryUsersScans_WhateverTheirStatus()
    {
        var alice = await NewUserAsync();
        var bob = await NewUserAsync();
        await InsertScanAsync(alice, FridgeScanStatus.Failed, Now);
        await InsertScanAsync(bob, FridgeScanStatus.Completed, Now);
        await InsertScanAsync(bob, FridgeScanStatus.Processing, Now.AddDays(-2));

        (await Scans.CountSinceAsync(Now.AddDays(-1), Token)).ShouldBe(2);
    }

    // ---------------------------------------------------------------- 13. statistics

    [Fact]
    public async Task GetStats_SummarisesTheDay_AndRanksTheUnmatchedLabels()
    {
        var user = await NewUserAsync();
        // Midday UTC of the current day: the scans below are 20 to 50 minutes before it, so they stay on that UTC day
        // whatever the time of the run (a run just after UTC midnight put them on the day before).
        var now = Now.Date.AddHours(12);
        var day = DateOnly.FromDateTime(now);

        // A completed fallback scan with an unmatched label.
        await InsertScanAsync(user, FridgeScanStatus.Completed, now.AddMinutes(-50), fromFallback: true, cost: 0.001m, latencyMs: 1000,
            detections: [Row(null, label: "Cheddar Cheese")]);

        // A confirmed scan: one Ready item accepted, one edited, one unmatched and rejected.
        await InsertScanAsync(user, FridgeScanStatus.Confirmed, now.AddMinutes(-40), cost: 0.002m, latencyMs: 3000, confirmedAt: now.AddMinutes(-39),
            detections:
            [
                Row(ShoppingSeed.Milk, outcome: DetectionOutcome.Accepted),
                Row(ShoppingSeed.Tomato, position: 1, label: "tomato", kind: DetectionMatchKind.Generalised, review: DetectionReview.NeedsReview, outcome: DetectionOutcome.Edited),
                Row(null, position: 2, label: "dragon fruit", outcome: DetectionOutcome.Rejected),
            ]);

        // A failed scan (no cost, no latency counted).
        await InsertScanAsync(user, FridgeScanStatus.Failed, now.AddMinutes(-30), countsTowardQuota: false, latencyMs: 500);

        // A poor photo: answered, no items, a photo problem.
        await InsertScanAsync(user, FridgeScanStatus.Completed, now.AddMinutes(-20), quality: ScanImageQuality.TooDark, latencyMs: 2000);

        var stats = await Scans.GetStatsAsync(now.Date.AddDays(-1), 10, Token);

        var today = stats.Days.Single(d => d.Day == day);
        today.Scans.ShouldBe(4);
        today.Failed.ShouldBe(1);
        today.FromFallback.ShouldBe(1);
        today.PoorPhotos.ShouldBe(1);
        today.Confirmed.ShouldBe(1);
        today.CostUsd.ShouldBe(0.003m);
        today.AverageLatencyMs.ShouldBe(2000, "the mean of the answered scans: 1000, 3000 and 2000 ms");
        today.Detections.ShouldBe(3);
        today.Accepted.ShouldBe(1);
        today.Edited.ShouldBe(1);
        today.Rejected.ShouldBe(1);
        today.ReadyShown.ShouldBe(1);
        today.ReadyAccepted.ShouldBe(1);

        stats.TopUnmatched.Select(u => u.Label).ShouldBe(["cheddar cheese", "dragon fruit"]);
        stats.TopUnmatched.Select(u => u.Count).ShouldBe([1, 1]);
    }

    [Fact]
    public async Task GetStats_WindowStartsAtTheGivenInstant()
    {
        var user = await NewUserAsync();
        await InsertScanAsync(user, FridgeScanStatus.Completed, Now.AddDays(-5));
        await InsertScanAsync(user, FridgeScanStatus.Completed, Now);

        var stats = await Scans.GetStatsAsync(Now.AddDays(-1), 5, Token);

        stats.Days.Sum(d => d.Scans).ShouldBe(1);
    }

}
