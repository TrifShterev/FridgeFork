using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>
/// The SnapMyFridge quota window (a rolling 24 hours, not the UTC day): the window starts 24 h before now, the stale
/// Processing cut-off is five minutes back, and <c>resetsAt</c> is the oldest counted scan + 24 h (now + 24 h when none is
/// counted). A movable clock moves the request time; the fake store records the windows the handler computes.
/// </summary>
public sealed class ScanQuotaWindowTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheWindowStarts24HoursBeforeNow_NotAtUtcMidnight()
    {
        var store = new FakeFridgeScanStore();

        await Handler(store, new MovableUtcClock(Now), RoleLevel.Pro).HandleAsync(Token);

        store.LastWindowStart.ShouldBe(Now.UtcDateTime - TimeSpan.FromHours(24));
    }

    [Fact]
    public async Task TheStaleProcessingCutOff_IsFiveMinutesBeforeNow()
    {
        var store = new FakeFridgeScanStore();

        await Handler(store, new MovableUtcClock(Now), RoleLevel.Pro).HandleAsync(Token);

        store.LastStaleBefore.ShouldBe(Now.UtcDateTime - TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task ResetsAt_IsTheOldestCountedScanPlus24Hours()
    {
        var oldest = Now.UtcDateTime.AddHours(-3);
        var store = new FakeFridgeScanStore { Usage = new ScanUsage(2, 0, oldest) };

        var quota = await Handler(store, new MovableUtcClock(Now), RoleLevel.Pro).HandleAsync(Token);

        quota.ResetsAt.ShouldBe(new DateTimeOffset(oldest.AddHours(24), TimeSpan.Zero));
        quota.UsedToday.ShouldBe(2);
        quota.Remaining.ShouldBe(7);
    }

    [Fact]
    public async Task WithNothingCounted_ResetsAtIsNowPlus24Hours()
    {
        var store = new FakeFridgeScanStore();

        var quota = await Handler(store, new MovableUtcClock(Now), RoleLevel.Pro).HandleAsync(Token);

        quota.ResetsAt.ShouldBe(Now.AddHours(24));
        quota.UsedToday.ShouldBe(0);
        quota.Remaining.ShouldBe(9);
    }

    [Fact]
    public async Task PastTheLimit_RemainingIsZero_NotNegative()
    {
        var store = new FakeFridgeScanStore { Usage = new ScanUsage(12, 0, Now.UtcDateTime.AddHours(-1)) };

        var quota = await Handler(store, new MovableUtcClock(Now), RoleLevel.Pro).HandleAsync(Token);

        quota.UsedToday.ShouldBe(12);
        quota.Remaining.ShouldBe(0);
    }

    [Fact]
    public async Task PremiumHasNoDailyLimit_SoRemainingIsNull()
    {
        var store = new FakeFridgeScanStore { Usage = new ScanUsage(40, 0, Now.UtcDateTime.AddHours(-1)) };

        var quota = await Handler(store, new MovableUtcClock(Now), RoleLevel.Premium).HandleAsync(Token);

        quota.DailyLimit.ShouldBeNull();
        quota.Remaining.ShouldBeNull();
        quota.UsedToday.ShouldBe(40);
    }

    [Fact]
    public async Task AUser_WithoutTheFeature_IsRefusedBeforeTheStoreIsAsked()
    {
        var store = new FakeFridgeScanStore();

        await Should.ThrowAsync<ActionForbiddenException>(() => Handler(store, new MovableUtcClock(Now), RoleLevel.User).HandleAsync(Token));
        store.UsageCalls.ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_IsRefusedWith401_AndTheStoreIsNotAsked()
    {
        var store = new FakeFridgeScanStore();
        var handler = new GetScanQuotaHandler(store, TestCaller.Guest, PlanAccessKit.For(TestCaller.Guest), new SnapFridgeOptions(), new MovableUtcClock(Now));

        await Should.ThrowAsync<AccessDeniedException>(() => handler.HandleAsync(Token));
        store.UsageCalls.ShouldBe(0);
    }

    [Fact]
    public void ResetsAt_IsTheOldestCountedScanPlus24Hours_InTheDto()
    {
        var oldest = new DateTime(2026, 11, 12, 1, 15, 0, DateTimeKind.Utc);
        var dto = ScanDetections.Quota(3, new ScanUsage(1, 0, oldest), Now.UtcDateTime);

        dto.ResetsAt.ShouldBe(new DateTimeOffset(2026, 11, 13, 1, 15, 0, TimeSpan.Zero));
        dto.Remaining.ShouldBe(2);
    }

    [Fact]
    public void SnapFridgeRules_ResetsAt_IsOldestPlus24Hours_AndNowPlus24WhenEmpty()
    {
        var oldest = new DateTime(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

        SnapFridgeRules.ResetsAt(oldest, Now.UtcDateTime).ShouldBe(new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));
        SnapFridgeRules.ResetsAt(null, Now.UtcDateTime).ShouldBe(Now.UtcDateTime.AddHours(24));
    }

    [Fact]
    public void SnapFridgeRules_WindowStart_IsNowMinus24Hours()
    {
        SnapFridgeRules.WindowStart(Now.UtcDateTime).ShouldBe(Now.UtcDateTime.AddHours(-24));
    }

    private static GetScanQuotaHandler Handler(FakeFridgeScanStore store, TimeProvider clock, RoleLevel level) =>
        new(store, TestCaller.At(level), PlanAccessKit.For(TestCaller.At(level)), new SnapFridgeOptions(), clock);

    /// <summary>A UTC clock the test moves forward.</summary>
    private sealed class MovableUtcClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now = _now.Add(by);

        public override DateTimeOffset GetUtcNow() => _now;
    }
}

/// <summary>
/// An <see cref="IFridgeScanStore"/> that answers the usage read with <see cref="Usage"/> and records the windows it was
/// asked for. Only <see cref="GetUsageAsync"/> is meaningful here; the other members are not used by these tests.
/// </summary>
internal sealed class FakeFridgeScanStore : IFridgeScanStore
{
    public ScanUsage Usage { get; init; } = new(0, 0, null);

    public DateTime? LastWindowStart { get; private set; }

    public DateTime? LastStaleBefore { get; private set; }

    public int UsageCalls { get; private set; }

    public Task<ScanUsage> GetUsageAsync(Guid userId, DateTime windowStartUtc, DateTime staleProcessingBeforeUtc, CancellationToken cancellationToken)
    {
        UsageCalls++;
        LastWindowStart = windowStartUtc;
        LastStaleBefore = staleProcessingBeforeUtc;
        return Task.FromResult(Usage);
    }

    public Task<ScanReservation> ReserveAsync(ScanReservationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> CompleteAsync(Guid scanId, ScanCompletion completion, int poorPhotoAllowance, DateTime windowStartUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task FailAsync(Guid scanId, string failureCode, int latencyMs, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<FridgeScanRecord?> GetAsync(Guid userId, Guid scanId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<FridgeScanPage> ListAsync(Guid userId, int skip, int take, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfirmScanOutcome> ConfirmAsync(Guid userId, Guid scanId, ScanConfirmation confirmation, int fridgeLimit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> DeleteAsync(Guid userId, Guid scanId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<FridgeScanStats> GetStatsAsync(DateTime sinceUtc, int topUnmatched, CancellationToken cancellationToken) => throw new NotSupportedException();
}
