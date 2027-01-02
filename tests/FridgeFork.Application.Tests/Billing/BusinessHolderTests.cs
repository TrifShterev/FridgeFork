using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Tests.Billing;

/// <summary><see cref="BusinessHolder"/>: which Owner holds an organization's Business subscription.</summary>
public sealed class BusinessHolderTests
{
    private static readonly Guid Senior = Guid.NewGuid();
    private static readonly Guid Junior = Guid.NewGuid();
    private static readonly Guid Former = Guid.NewGuid();
    private static readonly DateTime Base = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Subscription Row(Guid holder, SubscriptionStatus status = SubscriptionStatus.Active, int day = 0) =>
        new() { Id = Guid.NewGuid(), UserId = holder, Status = status, ContractConcludedAt = Base.AddDays(day) };

    [Fact]
    public void WithoutRows_NothingMoves() => BusinessHolder.NextHolder([], [Senior], Junior).ShouldBeNull();

    [Fact]
    public void ALiveHolder_KeepsTheRows_AlsoWhenAnotherOwnerIsNamed() =>
        BusinessHolder.NextHolder([Row(Junior)], [Senior, Junior], Senior).ShouldBeNull();

    [Fact]
    public void AFormerHolder_LosesTheRows_ToTheNamedOwner() =>
        BusinessHolder.NextHolder([Row(Former)], [Senior, Junior], Junior).ShouldBe(Junior);

    [Fact]
    public void AFormerHolder_WithNobodyNamed_LosesTheRows_ToTheLongestServing() =>
        BusinessHolder.NextHolder([Row(Former)], [Senior, Junior], null).ShouldBe(Senior);

    [Fact]
    public void WithoutALiveOwner_NothingMoves() => BusinessHolder.NextHolder([Row(Former)], [], null).ShouldBeNull();

    [Fact]
    public void OldRowsOfAFormerHolder_FollowTheRunningRowsLiveHolder() =>
        BusinessHolder.NextHolder([Row(Former, SubscriptionStatus.Ended), Row(Junior, day: 5)], [Senior, Junior], null).ShouldBe(Junior);

    [Fact]
    public void TheCurrentRow_IsTheRunningOne_ElseTheNewest()
    {
        var running = Row(Senior, SubscriptionStatus.Active);
        var newerEnded = Row(Junior, SubscriptionStatus.Ended, day: 10);

        BusinessHolder.Current([newerEnded, running]).ShouldBe(running);
        BusinessHolder.Current([Row(Senior, SubscriptionStatus.Ended), newerEnded]).ShouldBe(newerEnded);
        BusinessHolder.Current([]).ShouldBeNull();
    }

    [Fact]
    public void FirstLive_TakesTheCandidatesInOrder_ElseTheLongestServing()
    {
        BusinessHolder.FirstLive([Senior, Junior], Former, Junior).ShouldBe(Junior);
        BusinessHolder.FirstLive([Senior, Junior], Former, null).ShouldBe(Senior);
        BusinessHolder.FirstLive([], Former).ShouldBeNull();
    }
}
