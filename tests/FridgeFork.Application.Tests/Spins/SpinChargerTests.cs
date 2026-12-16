using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Application.Common;
using FridgeFork.Application.Spins;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Users;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Spins;

/// <summary>
/// The spin charge (<see cref="SpinCharger"/>) and the spin quota read (<see cref="GetSpinQuotaHandler"/>): round 0 is
/// free, a guest gets 401, the tier's limit is passed to the ledger per section, and the quota response shape.
/// </summary>
public sealed class SpinChargerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static readonly byte[] Key = new byte[32];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SpinCharger Charger(FakeSpinUsageStore store, TestCaller caller, PlanLimitsOptions? limits = null) =>
        new(new Lazy<ISpinUsageStore>(() => store), caller, limits ?? new PlanLimitsOptions(), new FixedUtcClock(Now));

    [Fact]
    public async Task RoundZero_IsNeverCharged_AndNeedsNoSignIn()
    {
        var store = new FakeSpinUsageStore();

        await Charger(store, TestCaller.Guest).ChargeAsync(Key, recipeRound: 0, menuRound: 0, Token);

        store.Reservations.ShouldBeEmpty();
    }

    [Fact]
    public async Task AGuest_SpinningAboveRoundZero_IsRefusedWith401()
    {
        var store = new FakeSpinUsageStore();

        await Should.ThrowAsync<AccessDeniedException>(() => Charger(store, TestCaller.Guest).ChargeAsync(Key, 1, 0, Token));
        store.Reservations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.User, SpinKind.Recipe, 1)]
    [InlineData(RoleLevel.Pro, SpinKind.Recipe, 9)]
    [InlineData(RoleLevel.Premium, SpinKind.Recipe, null)]
    [InlineData(RoleLevel.Admin, SpinKind.Menu, null)]
    public async Task ARecipeSpin_ReservesTheTierLimitOfItsLevel(RoleLevel level, SpinKind kind, int? expectedLimit)
    {
        var store = new FakeSpinUsageStore();
        var caller = TestCaller.At(level);

        if (kind == SpinKind.Recipe)
        {
            await Charger(store, caller).ChargeAsync(Key, recipeRound: 1, menuRound: 0, Token);
        }
        else
        {
            await Charger(store, caller).ChargeAsync(Key, recipeRound: 0, menuRound: 1, Token);
        }

        var reservation = store.Reservations.ShouldHaveSingleItem();
        reservation.Kind.ShouldBe(kind);
        reservation.Limit.ShouldBe(expectedLimit);
        reservation.NowUtc.ShouldBe(Now.UtcDateTime);
        reservation.Window.ShouldBe(TimeSpan.FromHours(24));
    }

    [Fact]
    public async Task AMenuSpin_UsesTheMenuLimit_NotTheRecipeLimit()
    {
        var store = new FakeSpinUsageStore();
        var limits = new PlanLimitsOptions { Pro = new PlanTierLimits { RecipeSpins = 5, MenuSpins = 2 } };

        await Charger(store, TestCaller.At(RoleLevel.Pro), limits).ChargeAsync(Key, recipeRound: 0, menuRound: 2, Token);

        var reservation = store.Reservations.ShouldHaveSingleItem();
        reservation.Kind.ShouldBe(SpinKind.Menu);
        reservation.Limit.ShouldBe(2);
        reservation.Round.ShouldBe(2);
    }

    [Fact]
    public async Task BothSectionsInOneRequest_ReserveTheRecipeFirst()
    {
        var store = new FakeSpinUsageStore();

        await Charger(store, TestCaller.At(RoleLevel.Pro)).ChargeAsync(Key, recipeRound: 1, menuRound: 3, Token);

        store.Reservations.Select(r => r.Kind).ShouldBe([SpinKind.Recipe, SpinKind.Menu]);
        store.Reservations[1].Round.ShouldBe(3);
    }

    [Fact]
    public async Task OneSectionAtRoundZero_IsNotReserved()
    {
        var store = new FakeSpinUsageStore();

        await Charger(store, TestCaller.At(RoleLevel.User)).ChargeAsync(Key, recipeRound: 0, menuRound: 1, Token);

        store.Reservations.Single().Kind.ShouldBe(SpinKind.Menu);
    }

    [Fact]
    public async Task AnAlreadyChargedSpin_IsAllowedAtTheLimit()
    {
        var store = new FakeSpinUsageStore { Outcome = SpinReserveOutcome.AlreadyCharged, Used = 1 };

        await Charger(store, TestCaller.At(RoleLevel.User)).ChargeAsync(Key, recipeRound: 1, menuRound: 0, Token);

        store.Reservations.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task OverTheLimit_Throws_WithTheSectionLimitUsageAndResetTime()
    {
        var oldest = Now.UtcDateTime.AddHours(-2);
        var store = new FakeSpinUsageStore { Outcome = SpinReserveOutcome.QuotaExceeded, Used = 1, Oldest = oldest };

        var ex = await Should.ThrowAsync<SpinQuotaExceededException>(() =>
            Charger(store, TestCaller.At(RoleLevel.User)).ChargeAsync(Key, recipeRound: 1, menuRound: 0, Token));

        ex.Section.ShouldBe(SpinKind.Recipe);
        ex.Limit.ShouldBe(1);
        ex.Used.ShouldBe(1);
        ex.ResetsAt.ShouldBe(new DateTimeOffset(oldest.AddHours(24), TimeSpan.Zero));
        ex.RetryAfter.ShouldBe(oldest.AddHours(24) - Now.UtcDateTime);
    }

    [Fact]
    public async Task OverTheLimit_WithNothingCounted_ResetsOneDayFromNow()
    {
        var store = new FakeSpinUsageStore { Outcome = SpinReserveOutcome.QuotaExceeded, Used = 0, Oldest = null };
        var limits = new PlanLimitsOptions { Free = new PlanTierLimits { RecipeSpins = 0 } };

        var ex = await Should.ThrowAsync<SpinQuotaExceededException>(() =>
            Charger(store, TestCaller.At(RoleLevel.User), limits).ChargeAsync(Key, recipeRound: 1, menuRound: 0, Token));

        ex.ResetsAt.ShouldBe(Now.AddHours(24));
        ex.Limit.ShouldBe(0);
    }

    [Fact]
    public void TheRetryAfter_IsAtLeastOneSecond()
    {
        var ex = new SpinQuotaExceededException(SpinKind.Menu, 1, 1, Now, TimeSpan.Zero);

        ex.RetryAfter.ShouldBe(TimeSpan.FromSeconds(1));
        ex.Section.ShouldBe(SpinKind.Menu);
    }

    [Fact]
    public void TheProblemCode_IsSpinQuotaExceeded()
    {
        SpinProblemCodes.SpinQuotaExceeded.ShouldBe("spin-quota-exceeded");
    }
}

/// <summary>The spin quota read (<c>GET /me/spins/quota</c>): per section, the limit, the used count, what is left and when it resets.</summary>
public sealed class GetSpinQuotaHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AGuest_IsRefusedWith401_AndTheLedgerIsNotAsked()
    {
        var store = new FakeSpinUsageStore();
        var handler = new GetSpinQuotaHandler(store, TestCaller.Guest, new PlanLimitsOptions(), new FixedUtcClock(Now), PlanAccessKit.For(TestCaller.Guest));

        await Should.ThrowAsync<AccessDeniedException>(() => handler.HandleAsync(Token));
        store.GetUsageCalls.ShouldBe(0);
    }

    [Fact]
    public async Task AFreeUser_WhoUsedTheirSpin_HasNoneLeft_AndResetsAtTheOldestPlusADay()
    {
        var oldest = Now.UtcDateTime.AddHours(-5);
        var store = new FakeSpinUsageStore
        {
            Usage = new SpinUsage(new SpinKindUsage(1, oldest), SpinKindUsage.None),
        };
        var handler = new GetSpinQuotaHandler(store, TestCaller.At(RoleLevel.User), new PlanLimitsOptions(), new FixedUtcClock(Now), PlanAccessKit.For(TestCaller.At(RoleLevel.User)));

        var quota = await handler.HandleAsync(Token);

        quota.Recipes.ShouldBe(new SpinSectionQuotaDto(Limit: 1, Used: 1, Remaining: 0, ResetsAt: new DateTimeOffset(oldest.AddHours(24), TimeSpan.Zero)));
        quota.Menus.ShouldBe(new SpinSectionQuotaDto(Limit: 1, Used: 0, Remaining: 1, ResetsAt: null));
    }

    [Fact]
    public async Task AProUser_WithSomeLeft_ReportsRemaining()
    {
        var store = new FakeSpinUsageStore
        {
            Usage = new SpinUsage(new SpinKindUsage(2, Now.UtcDateTime.AddHours(-1)), new SpinKindUsage(5, Now.UtcDateTime.AddHours(-3))),
        };
        var handler = new GetSpinQuotaHandler(store, TestCaller.At(RoleLevel.Pro), new PlanLimitsOptions(), new FixedUtcClock(Now), PlanAccessKit.For(TestCaller.At(RoleLevel.Pro)));

        var quota = await handler.HandleAsync(Token);

        quota.Recipes.Remaining.ShouldBe(7);
        quota.Menus.Remaining.ShouldBe(4);
    }

    [Fact]
    public async Task APremium_IsUnlimited_SoLimitAndRemainingAreNull()
    {
        var store = new FakeSpinUsageStore { Usage = new SpinUsage(new SpinKindUsage(40, Now.UtcDateTime.AddHours(-1)), SpinKindUsage.None) };
        var handler = new GetSpinQuotaHandler(store, TestCaller.At(RoleLevel.Premium), new PlanLimitsOptions(), new FixedUtcClock(Now), PlanAccessKit.For(TestCaller.At(RoleLevel.Premium)));

        var quota = await handler.HandleAsync(Token);

        quota.Recipes.Limit.ShouldBeNull();
        quota.Recipes.Remaining.ShouldBeNull();
        quota.Recipes.Used.ShouldBe(40);
    }

    [Fact]
    public async Task TheUsageIsReadOnce_PerQuotaRead()
    {
        var store = new FakeSpinUsageStore();
        var handler = new GetSpinQuotaHandler(store, TestCaller.At(RoleLevel.User), new PlanLimitsOptions(), new FixedUtcClock(Now), PlanAccessKit.For(TestCaller.At(RoleLevel.User)));

        await handler.HandleAsync(Token);

        store.GetUsageCalls.ShouldBe(1);
    }
}
