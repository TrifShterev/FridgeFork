using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Application.Common;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Spins;

/// <summary>
/// The spin rules (<see cref="SpinRules"/>): the rolling 24-hour window, the limit per level and section, the reset time,
/// and the query key that identifies one fridge search for the spin ledger. Pure: no database.
/// </summary>
public sealed class SpinRulesTests
{
    private static readonly Guid Apple = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Bread = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Cheese = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

    private static FridgeItemDto Item(Guid product, decimal? amount = null, Unit unit = Unit.Piece) =>
        new(product, amount is null && unit == Unit.Unspecified ? null : new QuantityDto(unit, amount));

    private static byte[] Key(IReadOnlyList<FridgeItemDto> items, int? min = null, int? max = null, IReadOnlyList<string>? diets = null) =>
        SpinRules.QueryKey(items, min, max, diets);

    // ---------------------------------------------------------------- the window and the limits

    [Fact]
    public void TheWindow_IsTwentyFourRollingHours()
    {
        SpinRules.Window.ShouldBe(TimeSpan.FromHours(24));
        SpinRules.Retention.ShouldBeGreaterThan(SpinRules.Window);
    }

    [Theory]
    [InlineData(RoleLevel.None, SpinKind.Recipe, 0)]
    [InlineData(RoleLevel.None, SpinKind.Menu, 0)]
    [InlineData(RoleLevel.User, SpinKind.Recipe, 1)]
    [InlineData(RoleLevel.User, SpinKind.Menu, 1)]
    [InlineData(RoleLevel.Pro, SpinKind.Recipe, 5)]
    [InlineData(RoleLevel.Pro, SpinKind.Menu, 5)]
    [InlineData(RoleLevel.Premium, SpinKind.Recipe, null)]
    [InlineData(RoleLevel.Premium, SpinKind.Menu, null)]
    [InlineData(RoleLevel.Admin, SpinKind.Recipe, null)]
    [InlineData(RoleLevel.SuperAdmin, SpinKind.Menu, null)]
    public void LimitFor_IsThePlansLimitOfTheSection(RoleLevel level, SpinKind kind, int? expected) =>
        SpinRules.LimitFor(level, kind, new PlanLimitsOptions()).ShouldBe(expected);

    [Fact]
    public void LimitFor_FollowsTheConfiguredTiers()
    {
        var limits = new PlanLimitsOptions { Free = new PlanTierLimits { RecipeSpins = 2, MenuSpins = 3 } };

        SpinRules.LimitFor(RoleLevel.User, SpinKind.Recipe, limits).ShouldBe(2);
        SpinRules.LimitFor(RoleLevel.User, SpinKind.Menu, limits).ShouldBe(3);
    }

    [Fact]
    public void WireName_IsRecipeOrMenu()
    {
        SpinRules.WireName(SpinKind.Recipe).ShouldBe("recipe");
        SpinRules.WireName(SpinKind.Menu).ShouldBe("menu");
    }

    [Fact]
    public void ResetsAt_IsTheOldestCountedSpinPlus24Hours()
    {
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        var oldest = new DateTime(2026, 11, 13, 7, 30, 0, DateTimeKind.Utc);

        SpinRules.ResetsAt(oldest, now).ShouldBe(new DateTime(2026, 11, 14, 7, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ResetsAt_WithNothingCounted_IsNowPlus24Hours()
    {
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);

        SpinRules.ResetsAt(null, now).ShouldBe(now.AddHours(24));
    }

    // ---------------------------------------------------------------- the query key

    [Fact]
    public void TheKey_IsSha256_32Bytes()
    {
        Key([Item(Apple, 2)]).Length.ShouldBe(32);
    }

    [Fact]
    public void TheProductOrder_DoesNotChangeTheKey()
    {
        var forward = Key([Item(Apple, 2), Item(Bread, 1), Item(Cheese, 300, Unit.Gram)]);
        var reversed = Key([Item(Cheese, 300, Unit.Gram), Item(Bread, 1), Item(Apple, 2)]);

        reversed.ShouldBe(forward);
    }

    [Fact]
    public void TheDietOrder_AndDuplicates_DoNotChangeTheKey()
    {
        var once = Key([Item(Apple, 2)], diets: ["vegan", "gluten-free"]);
        var reordered = Key([Item(Apple, 2)], diets: ["gluten-free", "vegan"]);
        var duplicated = Key([Item(Apple, 2)], diets: ["vegan", "gluten-free", "vegan"]);

        reordered.ShouldBe(once);
        duplicated.ShouldBe(once);
    }

    [Fact]
    public void NullAndEmptyDiets_GiveTheSameKey()
    {
        Key([Item(Apple, 2)], diets: null).ShouldBe(Key([Item(Apple, 2)], diets: []));
    }

    [Fact]
    public void AQuantityWrittenWithOrWithoutTrailingZeros_GivesTheSameKey()
    {
        var plain = Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Gram, 1.5m))]);
        var zeros = Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Gram, 1.50m))]);

        zeros.ShouldBe(plain);
    }

    [Fact]
    public void AChangedQuantity_IsANewSearch()
    {
        Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Gram, 500m))])
            .ShouldNotBe(Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Gram, 600m))]));
    }

    [Fact]
    public void AChangedUnit_IsANewSearch()
    {
        Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Gram, 500m))])
            .ShouldNotBe(Key([new FridgeItemDto(Bread, new QuantityDto(Unit.Kilogram, 500m))]));
    }

    [Fact]
    public void AChangedTimeFilter_IsANewSearch()
    {
        var items = new[] { Item(Apple, 2) };

        Key(items, min: 10, max: 30).ShouldNotBe(Key(items, min: 10, max: 45));
        Key(items, min: 10, max: 30).ShouldNotBe(Key(items, min: 5, max: 30));
        Key(items, min: 10, max: 30).ShouldNotBe(Key(items));
    }

    [Fact]
    public void AChangedDiet_IsANewSearch()
    {
        var items = new[] { Item(Apple, 2) };

        Key(items, diets: ["vegan"]).ShouldNotBe(Key(items, diets: ["vegetarian"]));
        Key(items, diets: ["vegan"]).ShouldNotBe(Key(items));
    }

    [Fact]
    public void ADifferentProductSet_IsANewSearch()
    {
        Key([Item(Apple, 2)]).ShouldNotBe(Key([Item(Bread, 2)]));
        Key([Item(Apple, 2)]).ShouldNotBe(Key([Item(Apple, 2), Item(Bread, 2)]));
    }

    [Fact]
    public void TheKey_IsDeterministic()
    {
        var items = new[] { Item(Apple, 2), Item(Bread, 1) };

        Key(items, 10, 30, ["vegan"]).ShouldBe(Key(items, 10, 30, ["vegan"]));
    }
}

/// <summary>A fixed UTC clock for the spin tests.</summary>
internal sealed class FixedUtcClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>An <see cref="ISpinUsageStore"/> that records the reservations and answers what the test configures.</summary>
internal sealed class FakeSpinUsageStore : ISpinUsageStore
{
    public List<(SpinKind Kind, int Round, int? Limit, DateTime NowUtc, TimeSpan Window)> Reservations { get; } = [];

    public SpinReserveOutcome Outcome { get; set; } = SpinReserveOutcome.Charged;

    public int Used { get; set; }

    public DateTime? Oldest { get; set; }

    public SpinUsage Usage { get; set; } = new(SpinKindUsage.None, SpinKindUsage.None);

    public int GetUsageCalls { get; private set; }

    public Task<SpinReservation> ReserveAsync(
        Guid userId,
        SpinKind kind,
        byte[] queryKey,
        int round,
        int? limit,
        DateTime nowUtc,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        Reservations.Add((kind, round, limit, nowUtc, window));
        return Task.FromResult(new SpinReservation(Outcome, Used, Oldest));
    }

    public Task<SpinUsage> GetUsageAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        GetUsageCalls++;
        return Task.FromResult(Usage);
    }

    public Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken) => Task.FromResult(0);
}
