using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>
/// The quota day boundary (plan section 12): a UTC day starts at 00:00:00.000, the stale-Processing cut-off is five minutes
/// back, and the reset time is the next midnight. A movable clock moves across midnight; the fake store records the
/// windows the handler computes.
/// </summary>
public sealed class ScanQuotaWindowTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Almost = new(2026, 11, 12, 23, 59, 59, 999, TimeSpan.Zero);

    [Fact]
    public async Task JustBeforeMidnightUtc_TheDayIsStillTheSameOne()
    {
        var clock = new MovableUtcClock(Almost);
        var store = new FakeFridgeScanStore { UsedByDay = { [new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc)] = 2 } };

        var quota = await Handler(store, clock, RoleLevel.Pro).HandleAsync(Token);

        store.LastDayStart.ShouldBe(new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc));
        quota.UsedToday.ShouldBe(2);
        quota.Remaining.ShouldBe(1);
        quota.ResetsAt.ShouldBe(new DateTimeOffset(2026, 11, 13, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task AtMidnightUtc_ANewDayStartsWithItsOwnCount()
    {
        // One millisecond later: the window is the 13th, whose count is empty.
        var clock = new MovableUtcClock(Almost);
        var store = new FakeFridgeScanStore { UsedByDay = { [new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc)] = 2 } };
        var handler = Handler(store, clock, RoleLevel.Pro);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        var quota = await handler.HandleAsync(Token);

        clock.GetUtcNow().UtcDateTime.ShouldBe(new DateTime(2026, 11, 13, 0, 0, 0, DateTimeKind.Utc));
        store.LastDayStart.ShouldBe(new DateTime(2026, 11, 13, 0, 0, 0, DateTimeKind.Utc));
        quota.UsedToday.ShouldBe(0);
        quota.Remaining.ShouldBe(3);
        quota.ResetsAt.ShouldBe(new DateTimeOffset(2026, 11, 14, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task TheStaleProcessingCutOff_IsFiveMinutesBeforeNow()
    {
        var now = new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);
        var store = new FakeFridgeScanStore();

        await Handler(store, new MovableUtcClock(now), RoleLevel.Pro).HandleAsync(Token);

        store.LastStaleBefore.ShouldBe(now.UtcDateTime - TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task PastTheLimit_RemainingIsZero_NotNegative()
    {
        var store = new FakeFridgeScanStore { UsedByDay = { [new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc)] = 5 } };

        var quota = await Handler(store, new MovableUtcClock(Almost), RoleLevel.Pro).HandleAsync(Token);

        quota.UsedToday.ShouldBe(5);
        quota.Remaining.ShouldBe(0);
    }

    [Fact]
    public async Task PremiumHasNoDailyLimit_SoRemainingIsNull()
    {
        var store = new FakeFridgeScanStore { UsedByDay = { [new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc)] = 40 } };

        var quota = await Handler(store, new MovableUtcClock(Almost), RoleLevel.Premium).HandleAsync(Token);

        quota.DailyLimit.ShouldBeNull();
        quota.Remaining.ShouldBeNull();
        quota.UsedToday.ShouldBe(40);
    }

    [Fact]
    public async Task AUser_WithoutTheFeature_IsRefusedBeforeTheStoreIsAsked()
    {
        var store = new FakeFridgeScanStore();

        await Should.ThrowAsync<ActionForbiddenException>(() => Handler(store, new MovableUtcClock(Almost), RoleLevel.User).HandleAsync(Token));
        store.UsageCalls.ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_IsRefusedWith401_AndTheStoreIsNotAsked()
    {
        var store = new FakeFridgeScanStore();
        var handler = new GetScanQuotaHandler(store, TestCaller.Guest, new SnapFridgeOptions(), new MovableUtcClock(Almost));

        await Should.ThrowAsync<AccessDeniedException>(() => handler.HandleAsync(Token));
        store.UsageCalls.ShouldBe(0);
    }

    [Fact]
    public void ResetsAt_IsTheNextUtcMidnight_EvenForAnInstantJustBeforeIt()
    {
        var dto = ScanDetections.Quota(3, 1, new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc));

        dto.ResetsAt.ShouldBe(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        dto.Remaining.ShouldBe(2);
    }

    private static GetScanQuotaHandler Handler(FakeFridgeScanStore store, TimeProvider clock, RoleLevel level) =>
        new(store, TestCaller.At(level), new SnapFridgeOptions(), clock);

    /// <summary>A UTC clock the test moves forward (the API test host has its own, <c>MutableTimeProvider</c>).</summary>
    private sealed class MovableUtcClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now = _now.Add(by);

        public override DateTimeOffset GetUtcNow() => _now;
    }
}

/// <summary>
/// An <see cref="IFridgeScanStore"/> that answers the usage read from a table of counts by day and records the windows it
/// was asked for. Only <see cref="GetUsageAsync"/> is meaningful here; the other members are not used by these tests.
/// </summary>
internal sealed class FakeFridgeScanStore : IFridgeScanStore
{
    public Dictionary<DateTime, int> UsedByDay { get; } = [];

    public DateTime? LastDayStart { get; private set; }

    public DateTime? LastStaleBefore { get; private set; }

    public int UsageCalls { get; private set; }

    public Task<ScanUsage> GetUsageAsync(Guid userId, DateTime dayStartUtc, DateTime staleProcessingBeforeUtc, CancellationToken cancellationToken)
    {
        UsageCalls++;
        LastDayStart = dayStartUtc;
        LastStaleBefore = staleProcessingBeforeUtc;
        return Task.FromResult(new ScanUsage(UsedByDay.GetValueOrDefault(dayStartUtc), 0));
    }

    public Task<ScanReservation> ReserveAsync(ScanReservationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> CompleteAsync(Guid scanId, ScanCompletion completion, int poorPhotoAllowance, DateTime dayStartUtc, CancellationToken cancellationToken) =>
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
